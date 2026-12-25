using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>対象ごとの帰結から数える走行全体の失敗の検査</summary>
public sealed class MutationRunResultFacts
{
    /// <summary>束ねた suite の基準実行の失敗が、その suite の名前で走行の失敗に残ること</summary>
    [Test]
    public async Task A_baseline_failure_inside_a_merged_suite_fails_the_run()
    {
        var failure = new PipelineFailure.WorkerFailed("crash");
        var suite = FakePipeline.RebuiltResult("Integration", [FakePipeline.MutantOf(0)]) with { BaselineFailure = failure };
        var run = Run(FakePipeline.RebuiltResult("Target", [FakePipeline.MutantOf(0)]) with { Suites = [suite] });

        await Assert.That(run.Failures.Single()).IsEqualTo(new TargetOutcome.Failed("Integration", failure, 0));
        await Assert.That(run.IsComplete).IsFalse();
        await Assert.That(run.State).IsEqualTo("failed");
    }

    /// <summary>test runner の失敗で判定できなかった変異を、全対象で合計すること</summary>
    [Test]
    public async Task Runner_failures_are_summed_over_all_targets()
    {
        await Assert.That(Run(Crashed("First"), Crashed("Second")).RunnerFailureCount).IsEqualTo(2);
    }

    /// <summary>一件の変異を test runner の失敗で判定できなかった対象</summary>
    private static TargetResult Crashed(string name) =>
        FakePipeline.RebuiltResult(name, [FakePipeline.MutantOf(0)]) with
        {
            Verdicts = new Dictionary<MutantId, MutantVerdict> { [new MutantId(0)] = new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("crash")) },
        };

    /// <summary>判定まで到達した対象だけの走行</summary>
    private static MutationRunResult Run(params TargetResult[] targets) =>
        new([.. targets.Select(target => new TargetOutcome.Completed(target))], new PhaseTimings(0, 0, 0, 0, 0, 0));
}
