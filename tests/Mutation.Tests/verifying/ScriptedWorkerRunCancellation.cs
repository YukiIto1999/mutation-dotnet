using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;

namespace Mutation.Tests;

/// <summary>一本の lane での変異実行を途中か実行の前に取り消す台本の実行</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>
    /// 一本の lane での変異実行と worker の終了の観測
    /// 変異実行を取り消すのは worker が指示を受けた時点
    /// </summary>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="reached">受信した指示の記録から取り消す時点に至ったかを決める条件</param>
    /// <param name="settled">判定が確定するたびに呼ぶ通知先</param>
    /// <param name="plans">共有の計画を実行順に並べた変異計画</param>
    /// <returns>判定と操作の記録と終了後の process の状態</returns>
    public async Task<ScriptedExecution> ExecuteCancellingAsync(
        TestRoster roster,
        Func<IReadOnlyList<WorkerCall>, bool> reached,
        Action<MutantId, MutantVerdict> settled,
        params MutantPlan[] plans
    )
    {
        using var cancellation = new CancellationTokenSource();
        using var orchestrator = new TestingOrchestrator(
            launch,
            roster,
            _ => { },
            detectionMatrix: false,
            Deadlines,
            concurrency: 1,
            Admission()
        );
        var running = orchestrator.ExecuteAsync(
            plans,
            new ExecutionControl(settled, cancellation.Token)
        );
        await CancelWhenAsync(cancellation, reached);
        var result = await running;
        var calls = await ReadJournalAsync();
        return new ScriptedExecution(result, calls, await StillRunningAsync(calls));
    }

    /// <summary>実行の前に取り消し済みの token を渡した変異実行と worker の終了の観測</summary>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="plans">共有の計画を実行順に並べた変異計画</param>
    /// <returns>判定と操作の記録と終了後の process の状態</returns>
    public async Task<ScriptedExecution> ExecuteAlreadyCancelledAsync(
        TestRoster roster,
        params MutantPlan[] plans
    )
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var orchestrator = new TestingOrchestrator(
            launch,
            roster,
            _ => { },
            detectionMatrix: false,
            Deadlines,
            concurrency: 1,
            Admission()
        );
        var result = await orchestrator.ExecuteAsync(
            plans,
            new ExecutionControl((_, _) => { }, cancellation.Token)
        );
        var calls = await ReadJournalAsync();
        return new ScriptedExecution(result, calls, await StillRunningAsync(calls));
    }
}
