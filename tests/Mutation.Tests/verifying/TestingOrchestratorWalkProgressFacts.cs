using Mutation.Domain;
using Mutation.Protocol;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行が伝える進みと、変異ごとに数える走らせたテストの数の検査</summary>
public sealed class TestingOrchestratorWalkProgressFacts
{
    /// <summary>変異の通らない位置でも、同じ位置の変異の間でも進みを伝え、終えれば全ての仕事を終えたと伝えること</summary>
    [Test]
    public async Task Every_position_and_the_end_of_the_walk_advance_the_reported_progress()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(1, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.A", Stepped(WorkerContract.OutcomeSurvived))
        );

        var (_, progress) = await run.ExecuteWalkReportingAsync(
            Roster,
            Walk(0, 1, 2),
            Certified(1, 0, 2),
            Certified(2, 0)
        );

        // 仕事は 不活性の実行と変異の実行で、位置 0 が 3、位置 1 が 1、位置 2 が 2 の計 6
        await Assert
            .That(progress.OfType<RunProgress.WalkAdvanced>().Select(advanced => advanced.Percent))
            .IsEquivalentTo(
                [16, 33, 50, 66, 83, 100],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    /// <summary>走らせたテストの数に、単位を途中で打ち切れば始めたテストだけを数え、新規 process に回した変異では共有実行の分も足すこと</summary>
    [Test]
    public async Task Executed_tests_count_what_started_and_include_the_walk_before_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A,W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.A", executed: 1)),
            Step(
                2,
                "W.A,W.B",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    changes: "Target:Registry.Items",
                    executed: 2
                )
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Units([0, 1], [2]),
            1,
            Certified(1, 0, 1),
            Certified(2, 0, 1)
        );

        var executed = execution.Result.Timings.ToDictionary(
            timing => timing.MutantId.Value,
            timing => timing.ExecutedTests
        );
        await Assert.That(executed[1]).IsEqualTo(1);
        await Assert.That(executed[2]).IsEqualTo(5);
    }
}
