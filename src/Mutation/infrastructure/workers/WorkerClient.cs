using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Mutation.Protocol;
using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>worker process 一つとの一行 JSON のやり取り</summary>
public sealed partial class WorkerClient : IDisposable
{
    /// <summary>一行 JSON の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web);

    /// <summary>応答 pipe が閉じた後に、worker の終了の通知を待つ上限</summary>
    private static readonly TimeSpan ExitAfterClosedPipe = TimeSpan.FromSeconds(5);

    /// <summary>worker の process</summary>
    private readonly Process process;

    /// <summary>応答の期限を測る時計</summary>
    private readonly WorkerTiming timing;

    /// <summary>指示を流す側の匿名パイプ</summary>
    private readonly AnonymousPipeServerStream requestPipe;

    /// <summary>応答を受ける側の匿名パイプ</summary>
    private readonly AnonymousPipeServerStream responsePipe;

    /// <summary>指示の書き込み口</summary>
    private readonly StreamWriter requestWriter;

    /// <summary>応答の読み取り口</summary>
    private readonly StreamReader responseReader;

    /// <summary>実 stdout の回収と目印の待ち合わせ</summary>
    private readonly WorkerOutputBuffer output = new();

    /// <summary>要求された走行だけのプロトコル証跡の保存先 directory</summary>
    private readonly string? evidenceDirectory;

    /// <summary>初回の要求で決めるこの worker 専用の証跡 file</summary>
    private string? evidencePath;

    /// <summary>送った指示の連番。目印との突き合わせに使う値</summary>
    private int sequence;

    /// <summary>専用 pipe での往復に必要な資源を引き取る構築</summary>
    /// <param name="process">起動済みの worker</param>
    /// <param name="requestPipe">要求を送る側の pipe</param>
    /// <param name="responsePipe">応答を読む側の pipe</param>
    /// <param name="evidenceDirectory">証跡を求める場合の保存先</param>
    /// <param name="timing">応答の期限を測る時計</param>
    private WorkerClient(
        Process process,
        AnonymousPipeServerStream requestPipe,
        AnonymousPipeServerStream responsePipe,
        string? evidenceDirectory,
        WorkerTiming timing
    )
    {
        this.process = process;
        this.timing = timing;
        this.requestPipe = requestPipe;
        this.responsePipe = responsePipe;
        this.evidenceDirectory = evidenceDirectory;
        requestWriter = new StreamWriter(requestPipe, new UTF8Encoding(false)) { AutoFlush = true };
        responseReader = new StreamReader(responsePipe, new UTF8Encoding(false));
    }

    /// <summary>process が既に終了しているか</summary>
    public bool HasExited => process.HasExited;

    /// <summary>子孫を含む負荷を観測する worker の process ID</summary>
    internal int ProcessId => process.Id;

    /// <summary>worker process の起動</summary>
    /// <param name="launch">テスト実行体の起動条件と結果の置き場</param>
    /// <param name="environment">worker へ渡す追加の環境変数</param>
    /// <returns>起動済みの worker</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">host 実行体の起動失敗</exception>
    public static ValueTask<WorkerClient> StartAsync(
        WorkerLaunchPlan launch,
        IReadOnlyDictionary<string, string>? environment = null
    ) => launch is { Strict: true, TestRunner: NativeRunner.TestingPlatformApplication, Host.TestDeploymentMount: { } mount }
        ? new(MountParent.Enqueue(launch, mount, environment))
        : ValueTask.FromResult(Open(launch, null, environment));

    private static WorkerClient Open(WorkerLaunchPlan launch, string? mount, IReadOnlyDictionary<string, string>? environment)
    {
        var host = launch.Host;
        var requestPipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var responsePipe = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        Process process;
        try
        {
            process = Spawn(launch, mount, requestPipe.GetClientHandleAsString(),
                responsePipe.GetClientHandleAsString(), environment);
        }
        catch
        {
            requestPipe.Dispose();
            responsePipe.Dispose();
            throw;
        }

        requestPipe.DisposeLocalCopyOfClientHandle();
        responsePipe.DisposeLocalCopyOfClientHandle();
        var client = new WorkerClient(process, requestPipe, responsePipe, host.EvidenceDirectory, launch.Timing);
        try
        {
            client.StartDraining();
        }
        catch
        {
            client.Dispose();
            throw;
        }
        return client;
    }

    /// <summary>一件の要求と応答の交換</summary>
    /// <param name="request">送る指示</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="cancellation">取り消しの要求。要求を受けたら応答を待たずに process を殺す</param>
    /// <returns>応答の観測または証跡の保存失敗を伴う交換結果</returns>
    public Task<WorkerExchange> SendAsync(WorkerRequest request, TimeSpan timeout, CancellationToken cancellation = default) =>
        evidenceDirectory is { } directory
            ? SendWithEvidenceAsync(directory, request, timeout, cancellation)
            : ExchangeAsync(request, timeout, null, cancellation);

    /// <summary>専用 pipe での要求と応答の交換</summary>
    /// <param name="request">worker に送る指示</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="cancellation">待つ間に process を止める取り消しの要求</param>
    /// <param name="writer">この交換の証跡の書き込み口</param>
    /// <returns>応答または停止の観測を含む交換結果</returns>
    private async Task<WorkerExchange> ExchangeAsync(
        WorkerRequest request,
        TimeSpan timeout,
        StreamWriter? writer,
        CancellationToken cancellation
    )
    {
        var seq = Interlocked.Increment(ref sequence);
        var json = JsonSerializer.Serialize(request, Serializer);
        if (
            writer is not null
            && await WriteEvidenceAsync(writer, $"{{\"seq\":{seq},\"request\":{json}}}", flush: true).ConfigureAwait(false) is { } writeFailure
        )
        {
            return new WorkerExchange(null, output.Take()) { EvidenceFailure = writeFailure };
        }

        string? stop = null;
        try
        {
            await requestWriter.WriteLineAsync(json).ConfigureAwait(false);
        }
        catch (IOException)
        {
            stop = "broken-pipe";
        }

        if (stop is null && request is WorkerRequest.Run { MatrixRunId: { } runId } run)
        {
            return await ReadMatrixAsync(runId, run.TestIds, seq, timeout, writer, cancellation).ConfigureAwait(false);
        }

        return await ReadFinalAsync(seq, timeout, writer, stop, cancellation).ConfigureAwait(false);
    }

    /// <summary>途中通知を伴わない worker の最終応答</summary>
    /// <param name="seq">要求完了の目印に対応する連番</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="writer">証跡を保存する場合の書き込み口</param>
    /// <param name="stop">送信時に接続を失った場合の停止理由</param>
    /// <param name="cancellation">worker を停止する取り消しの要求</param>
    /// <returns>応答または停止の観測を含む交換結果</returns>
    private async Task<WorkerExchange> ReadFinalAsync(int seq, TimeSpan timeout, StreamWriter? writer, string? stop,
        CancellationToken cancellation)
    {
        string? line = null;
        var expired = false;
        if (stop is null)
        {
            try
            {
                var pending = responseReader.ReadLineAsync(CancellationToken.None).AsTask();
                line = await timing.WaitAsync(pending, process.Id, seq, timeout, cancellation).ConfigureAwait(false);
                if (line is not null)
                {
                    await output.Completion(seq).WaitAsync(TimeSpan.FromSeconds(5), cancellation).ConfigureAwait(false);
                }
                else
                {
                    await AwaitExitAfterClosedPipeAsync().ConfigureAwait(false);
                }
            }
            catch (TimeoutException) when (line is not null)
            {
                // stdout の区切りがなくても判定の根拠は専用 pipe のテスト結果に限る
            }
            catch (Exception error) when (error is TimeoutException or OperationCanceledException or IOException)
            {
                (stop, expired) = StopReason(error, cancellation.IsCancellationRequested);
                Kill();
            }
        }

        var response = stop is null && line is not null ? Parse(line) : null;
        if (
            writer is not null
            && await WriteOutcomeAsync(writer, seq, response is not null, line, stop).ConfigureAwait(false) is { } recordFailure
        )
        {
            return new WorkerExchange(null, output.Take()) { EvidenceFailure = recordFailure };
        }

        return new WorkerExchange(response, output.Take(), DeadlineExpired: expired);
    }

    /// <summary>応答 pipe が閉じた worker の終了を、短い上限まで待つ</summary>
    /// <remarks>
    /// pipe の終端は process の消滅と同時に届くが、終了の通知はその後に届くことがあり、すぐに見ると終了前と区別できない。
    /// 上限を過ぎても終了していなければ、終了の観測が無いまま進む
    /// </remarks>
    private async Task AwaitExitAfterClosedPipeAsync()
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(ExitAfterClosedPipe).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 終了を観測できなかったことは HasExited が偽のまま伝える
        }
    }

    /// <summary>応答を中断した原因を示す証跡の値</summary>
    /// <param name="error">応答または stdout の待機の失敗</param>
    /// <param name="cancelled">呼び出し側が取り消したか</param>
    /// <returns>停止の理由と応答の期限切れの有無</returns>
    private static (string Reason, bool Expired) StopReason(Exception error, bool cancelled) =>
        (cancelled, error is TimeoutException) switch
        {
            (true, _) => ("cancelled", false),
            (_, true) => ("deadline", true),
            _ => ("broken-pipe", false),
        };

    /// <summary>応答一行の解釈。壊れていれば不在</summary>
    private static WorkerResponse? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<WorkerResponse>(line, Serializer);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>stdout / stderr の吸い上げの開始</summary>
    private void StartDraining()
    {
        process.OutputDataReceived += (_, e) => output.OnLine(e.Data);
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }
}
