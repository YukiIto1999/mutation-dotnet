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

    /// <summary>子孫を含む常駐メモリの測定と上限の見張り。上限を超えた worker を止める</summary>
    private readonly HostSampling sampling;

    /// <summary>worker の process の終了の通知。出力を引き継いだ別の process が残っていても届く</summary>
    private readonly TaskCompletionSource exited = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    /// <summary>要求された走行だけのプロトコル証跡の保存先 directory</summary>
    private readonly string? evidenceDirectory;

    /// <summary>初回の要求で決めるこの worker 専用の証跡 file</summary>
    private string? evidencePath;

    /// <summary>送った指示の連番。証跡の要求と応答を対にする値</summary>
    private int sequence;

    /// <summary>worker との往復に必要な資源を引き取る構築</summary>
    /// <param name="process">起動済みの worker</param>
    /// <param name="channel">worker に渡した接続先を待つ接続</param>
    /// <param name="launch">証跡の保存先、応答を待つ時計、常駐メモリの上限を持つ起動条件</param>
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

    /// <summary>子孫を含む常駐メモリの、起動からここまでの最大。測れなければ不在</summary>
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
            process = Spawn(launch, mount, channel.Address, environment);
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
    /// <param name="cancellation">取り消しの要求。要求を受けたら応答を待たずに process を殺す</param>
    /// <returns>応答の観測または証跡の保存失敗を伴う交換結果</returns>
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

        // 起動を終えて接続するまでの待ちと、要求の送信も応答の期限に含める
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
    /// <returns>応答または停止の観測を含む交換結果</returns>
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

    /// <summary>接続を閉じた worker の終了を、短い上限まで待つ</summary>
    /// <remarks>
    /// 接続の終端は process の消滅と同時に届くが、終了の通知はその後に届くことがあり、すぐに見ると終了前と区別できない。
    /// 上限を過ぎても終了していなければ、終了の観測が無いまま進む
    /// </remarks>
    private async Task AwaitExitNoticeAsync()
    {
        try
        {
            await exited.Task.WaitAsync(timing.ExitNotice).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 終了を観測できなかったことは HasExited が偽のまま伝える
        }
    }

    /// <summary>応答を得られなかった worker の停止</summary>
    /// <param name="error">応答の待機の失敗</param>
    /// <param name="cancelled">呼び出し側が取り消したか</param>
    /// <returns>証跡に書く停止の理由と、超えた上限。常駐メモリの上限の見張りが先に止めていれば、期限ではなくその上限</returns>
    private async Task<(string Reason, Overrun? Overrun)> StopAsync(Exception error, bool cancelled)
    {
        if (!cancelled && error is IOException)
        {
            await AwaitExitNoticeAsync().ConfigureAwait(false);
        }

        Kill();
        return (cancelled, sampling.Exceeded, error) switch
        {
            (true, _, _) => ("cancelled", null),
            (_, { } limit, _) => Exceeded(limit),
            (_, _, TimeoutException) => ("deadline", new Overrun.Deadline()),
            _ => ("broken-pipe", null),
        };
    }

    /// <summary>常駐メモリの上限の見張りが worker を止めたことの、停止の理由</summary>
    private static (string Reason, Overrun Overrun) Exceeded(long limitBytes) =>
        ("memory", new Overrun.Memory(limitBytes));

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

    /// <summary>stdout / stderr の読み捨てと、接続せずに終わる worker の見張りの開始</summary>
    /// <remarks>読まなければ、多く書くテストが pipe の空きを待って止まる</remarks>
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
