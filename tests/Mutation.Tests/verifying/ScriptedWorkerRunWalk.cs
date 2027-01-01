using System.Collections.Concurrent;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;

namespace Mutation.Tests;

/// <summary>証明付き共有実行の途中で取り消す台本の実行</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>証明付きの計画を終えるまでの判定と隔離の理由と process の残存</summary>
    public async Task<(
        ScriptedExecution Execution,
        IReadOnlyList<RunProgress> Progress
    )> ExecuteWalkReportingAsync(TestRoster roster, WalkBasis walk, params MutantPlan[] plans)
    {
        var progress = new ConcurrentQueue<RunProgress>();
        using var orchestrator = new TestingOrchestrator(
            launch,
            roster,
            progress.Enqueue,
            detectionMatrix: false,
            Deadlines,
            concurrency: 1,
            Admission()
        )
        {
            Walk = walk,
        };
        var result = await orchestrator.ExecuteAsync(plans, ExecutionControl.None);
        var calls = await ReadJournalAsync();
        return (
            new ScriptedExecution(result, calls, await StillRunningAsync(calls)),
            [.. progress]
        );
    }

    /// <summary>
    /// 一本の walker での証明付き共有実行(worker が指示を受けた時点で取り消し)
    /// 進捗と worker の終了の観測
    /// </summary>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="walk">直列の対照の観測</param>
    /// <param name="reached">受信した指示の記録から取り消す時点に至ったかを決める条件</param>
    /// <param name="plans">変異計画</param>
    /// <returns>判定と操作の記録と終了後の process の状態と受けた進捗の列</returns>
    public async Task<(
        ScriptedExecution Execution,
        IReadOnlyList<RunProgress> Progress
    )> ExecuteWalkCancellingAsync(
        TestRoster roster,
        WalkBasis walk,
        Func<IReadOnlyList<WorkerCall>, bool> reached,
        params MutantPlan[] plans
    )
    {
        var progress = new ConcurrentQueue<RunProgress>();
        using var cancellation = new CancellationTokenSource();
        using var orchestrator = new TestingOrchestrator(
            launch,
            roster,
            progress.Enqueue,
            detectionMatrix: false,
            Deadlines,
            concurrency: 1,
            Admission()
        )
        {
            Walk = walk,
        };
        var running = orchestrator.ExecuteAsync(
            plans,
            new ExecutionControl((_, _) => { }, cancellation.Token)
        );
        await CancelWhenAsync(cancellation, reached);
        var result = await running;
        var calls = await ReadJournalAsync();
        return (
            new ScriptedExecution(result, calls, await StillRunningAsync(calls)),
            [.. progress]
        );
    }
}
