using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.ShardedBaselineScript;

namespace Mutation.Tests;

/// <summary>基準観測の収集が起こす worker の数と、収集の終わりや取り消しで worker を止めることの検査</summary>
/// <remarks>台本に基づく実 process の worker による観測</remarks>
public sealed class BaselineExecutionWorkerFacts
{
    /// <summary>baseline の途中で取り消すと、worker を止め、完了した基準観測を返さないことの検査</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task Cancelling_the_baseline_stops_the_workers_without_reporting_a_finished_observation()
    {
        using var run = new ScriptedWorkerRun(
            new Dictionary<string, int>
            {
                [WorkerCall.DiscoverRequest] = ScriptedWorkerRun.NeverAnswers,
            },
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(AllIds()))
        );

        var execution = await run.BaselineCancellingAsync(
            Concurrency,
            calls => calls.Any(call => call.Request == WorkerCall.DiscoverRequest)
        );

        await Assert.That(execution.Outcome.IsFailed(out _, out _)).IsTrue();
        await Assert.That(execution.BaselineRuns()).IsEmpty();
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>被覆の収集を終えた worker のそれぞれへ、終了の指示を最後に送ることの検査</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task Every_worker_that_collected_a_shard_is_asked_to_exit_last()
    {
        using var run = new ScriptedWorkerRun([
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(AllIds())),
            .. BaselineScript(Enumerable.Range(0, TestCount)),
        ]);

        var execution = await run.BaselineAsync(Concurrency);

        var lastRequests = execution
            .Calls.GroupBy(call => call.Pid)
            .Select(group => group.Last().Request)
            .ToArray();
        await Assert
            .That(lastRequests)
            .IsEquivalentTo([WorkerCall.ShutdownRequest, WorkerCall.ShutdownRequest]);
    }

    /// <summary>worker が一本のとき、テストを発見した worker が被覆の収集も担い、別の worker を起こさないことの検査</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task With_one_lane_the_worker_that_discovered_the_tests_collects_the_baseline_too()
    {
        using var run = new ScriptedWorkerRun([
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(AllIds())),
            .. BaselineScript(Enumerable.Range(0, TestCount)),
        ]);

        var execution = await run.BaselineAsync(SingleLane);

        await Assert.That(execution.Calls.Select(call => call.Pid).Distinct().Count()).IsEqualTo(1);
    }
}
