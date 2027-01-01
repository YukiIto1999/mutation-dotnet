using System.Diagnostics;
using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>worker process 一つとの一行 JSON のやり取り</summary>
public sealed partial class WorkerClient : IDisposable
{
    /// <summary>一行 JSON の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web);

    /// <summary>worker の process</summary>
    private readonly Process process;

    /// <summary>応答の期限を測る時計</summary>
    private readonly WorkerTiming timing;

    /// <summary>指示と応答の接続</summary>
    private readonly WorkerChannel channel;

    /// <summary>
    /// 子孫を含む常駐メモリの測定と上限の見張り
    /// 上限を超えた worker の停止
    /// </summary>
    private readonly HostSampling sampling;

    /// <summary>
    /// worker の process の終了の通知
    /// 出力を引き継いだ別の process が残っていても届く通知
    /// </summary>
    private readonly TaskCompletionSource exited = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    /// <summary>要求された走行だけのプロトコル証跡の保存先 directory</summary>
    private readonly string? evidenceDirectory;

    /// <summary>初回の要求で決めるこの worker 専用の証跡 file</summary>
    private string? evidencePath;

    /// <summary>
    /// 送った指示の連番
    /// 証跡の要求と応答を対にする値
    /// </summary>
    private int sequence;

    /// <summary>worker との往復に必要な資源を引き取る構築</summary>
    /// <param name="process">起動済みの worker</param>
    /// <param name="channel">worker に渡した接続先を待つ接続</param>
    /// <param name="launch">証跡の保存先・応答を待つ時計・常駐メモリの上限を持つ起動条件</param>
    private WorkerClient(Process process, WorkerChannel channel, WorkerLaunchPlan launch)
    {
        this.process = process;
        this.channel = channel;
        evidenceDirectory = launch.Host.EvidenceDirectory;
        timing = launch.Timing;
        var footprint = launch.Footprint ?? HostMemory.TreePeakBytes;
        sampling = new HostSampling(
            () => process.HasExited ? null : footprint(process.Id),
            launch.MemoryLimitBytes,
            Kill
        );
    }

    /// <summary>process が既に終了しているか</summary>
    public bool HasExited => process.HasExited;

    /// <summary>子孫を含む常駐メモリについて起動からここまでに測った最大値(測れなければ不在)</summary>
    internal long? MeasurePeak() => sampling.MeasurePeak();

    /// <summary>worker process の起動</summary>
    /// <param name="launch">テスト実行体の起動条件と結果の置き場</param>
    /// <param name="environment">worker へ渡す追加の環境変数</param>
    /// <returns>起動済みの worker</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">host 実行体の起動失敗</exception>
    public static ValueTask<WorkerClient> StartAsync(
        WorkerLaunchPlan launch,
        IReadOnlyDictionary<string, string>? environment = null
    ) =>
        launch
            is {
                Strict: true,
                TestRunner: NativeRunner.TestingPlatformApplication,
                Host.TestDeploymentMount: { } mount
            }
            ? new(MountParent.Enqueue(launch, mount, environment))
            : ValueTask.FromResult(Open(launch, null, environment));

    /// <summary>接続を用意して worker を起動し出力の読み捨てと終了の見張りを始めた往復の口</summary>
    /// <param name="launch">テスト実行体の起動条件と結果の置き場</param>
    /// <param name="mount">配備先を見せる mount の場所(使わなければ不在)</param>
    /// <param name="environment">worker へ渡す追加の環境変数</param>
    /// <returns>起動済みの worker</returns>
    private static WorkerClient Open(
        WorkerLaunchPlan launch,
        string? mount,
        IReadOnlyDictionary<string, string>? environment
    )
    {
        var channel = new WorkerChannel();
        Process process;
        try
        {
            process = Spawn(StartInfo(launch, mount, channel.Address, environment, File.Exists));
        }
        catch
        {
            channel.Dispose();
            throw;
        }

        var client = new WorkerClient(process, channel, launch);
        try
        {
            client.Observe();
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
    /// <param name="cancellation">
    /// 取り消しの要求
    /// 要求を受けたら応答を待たずに process を殺す処理
    /// </param>
    /// <returns>応答の観測か証跡の保存失敗を伴う交換結果</returns>
    public Task<WorkerExchange> SendAsync(
        WorkerRequest request,
        TimeSpan timeout,
        CancellationToken cancellation = default
    ) =>
        evidenceDirectory is { } directory
            ? SendWithEvidenceAsync(directory, request, timeout, cancellation)
            : ExchangeAsync(request, timeout, null, cancellation);

    /// <summary>worker との接続での要求と応答の交換</summary>
    /// <param name="request">worker に送る指示</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="cancellation">待つ間に process を止める取り消しの要求</param>
    /// <param name="writer">この交換の証跡の書き込み口</param>
    /// <returns>応答か停止の観測を含む交換結果</returns>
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
            && await WriteEvidenceAsync(
                    writer,
                    $"{{\"seq\":{seq},\"request\":{json}}}",
                    flush: true
                )
                .ConfigureAwait(false)
                is { } writeFailure
        )
        {
            return new WorkerExchange(null) { EvidenceFailure = writeFailure };
        }

        // 起動を終えて接続するまでの待ちと要求の送信も含めた応答の期限
        var first = channel.ExchangeAsync(json);
        return request is WorkerRequest.Run { MatrixRunId: { } runId } run
            ? await ReadMatrixAsync(
                    new MatrixReceipts(runId, run.TestIds),
                    first,
                    seq,
                    timeout,
                    writer,
                    cancellation
                )
                .ConfigureAwait(false)
            : await ReadFinalAsync(first, seq, timeout, writer, cancellation).ConfigureAwait(false);
    }

    /// <summary>途中通知を伴わない worker の最終応答</summary>
    /// <param name="first">要求の送信から応答の一行までの受信</param>
    /// <param name="seq">この worker に送った要求の連番</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="writer">証跡を保存する場合の書き込み口</param>
    /// <param name="cancellation">worker を停止する取り消しの要求</param>
    /// <returns>応答か停止の観測を含む交換結果</returns>
    private async Task<WorkerExchange> ReadFinalAsync(
        Task<string?> first,
        int seq,
        TimeSpan timeout,
        StreamWriter? writer,
        CancellationToken cancellation
    )
    {
        string? line = null;
        string? stop = null;
        Overrun? overrun = null;
        try
        {
            line = await timing
                .WaitAsync(first, process.Id, seq, timeout, cancellation)
                .ConfigureAwait(false);
            if (line is null)
            {
                await AwaitExitNoticeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error)
            when (error is TimeoutException or OperationCanceledException or IOException)
        {
            (stop, overrun) = await StopAsync(error, cancellation.IsCancellationRequested)
                .ConfigureAwait(false);
        }

        var response = line is null ? null : Parse(line);
        if (stop is null && response is null && sampling.Exceeded is { } limit)
        {
            (stop, overrun) = Exceeded(limit);
        }
        if (
            writer is not null
            && await WriteOutcomeAsync(writer, seq, response is not null, line, stop)
                .ConfigureAwait(false)
                is { } recordFailure
        )
        {
            return new WorkerExchange(null) { EvidenceFailure = recordFailure };
        }

        return new WorkerExchange(response, overrun);
    }

    /// <summary>応答一行の解釈(壊れていれば不在)</summary>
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

    /// <summary>stdout / stderr の読み捨てと接続せずに終わる worker の見張りの開始</summary>
    /// <remarks>読まない場合は多く書くテストが pipe の空きを待って停止</remarks>
    private void Observe()
    {
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.Exited += (_, _) =>
        {
            channel.Abandon();
            exited.TrySetResult();
        };
        process.EnableRaisingEvents = true;
    }
}
