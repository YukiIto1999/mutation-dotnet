using Mutation.Infrastructure.Workers;

namespace Mutation.Tests;

/// <summary>台本の worker での基準観測の収集と、その途中の取り消し</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>worker が指示を受けた時点で取り消す、基準観測の収集と worker の終了の観測</summary>
    /// <param name="concurrency">同時に走らせる worker 数</param>
    /// <param name="reached">受信した指示の記録から、取り消す時点に至ったかを決める条件</param>
    /// <returns>基準観測の収集結果と操作の記録および終了後の process の状態</returns>
    public async Task<ScriptedBaseline> BaselineCancellingAsync(
        int concurrency,
        Func<IReadOnlyList<WorkerCall>, bool> reached
    )
    {
        using var cancellation = new CancellationTokenSource();
        var running = BaselineExecution.RunAsync(
            launch,
            concurrency,
            attributeCoverage: true,
            cancellation.Token
        );
        await CancelWhenAsync(cancellation, reached);
        var outcome = await running;
        var calls = await ReadJournalAsync();
        return new ScriptedBaseline(outcome, calls, await StillRunningAsync(calls));
    }

    /// <summary>基準観測の収集と worker の終了の観測</summary>
    /// <param name="concurrency">同時に走らせる worker 数</param>
    /// <returns>基準観測の収集結果と操作の記録および終了後の process の状態</returns>
    public async Task<ScriptedBaseline> BaselineAsync(int concurrency)
    {
        var outcome = await BaselineExecution.RunAsync(
            launch,
            concurrency,
            attributeCoverage: true,
            CancellationToken.None
        );
        var calls = await ReadJournalAsync();
        return new ScriptedBaseline(outcome, calls, await StillRunningAsync(calls));
    }
}
