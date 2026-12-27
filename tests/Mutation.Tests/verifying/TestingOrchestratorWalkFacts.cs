using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>直列の対照の順をたどる証明付き共有実行の境界の検査</summary>
public sealed class TestingOrchestratorWalkFacts
{
    /// <summary>事前状態から走らせた被覆テストの失敗と、全ての被覆テストの成功を、新規 process を使わずに確定すること</summary>
    [Test]
    public async Task Covering_tests_settle_kills_and_survivals_in_the_walked_order()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            Step(2, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived))
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(2, 0, 1),
            1,
            Certified(1, 0),
            Certified(2, 2, 1)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedRuns()).IsEmpty();
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(0);
        await Assert
            .That(Steps(execution))
            .IsEquivalentTo(
                [
                    "observe:-1:W.C",
                    "observe:2:W.C",
                    "observe:-1:W.A",
                    "observe:1:W.A",
                    "plain:-1:W.A",
                    "observe:-1:W.B",
                    "observe:2:W.B",
                ],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>複数のテストを持つ単位を一歩で走らせ、単位の後のテストの失敗も検出にし、同じ単位の被覆テストで歩を重ねないこと</summary>
    [Test]
    public async Task A_class_unit_runs_its_tests_in_one_step_and_reports_the_failing_member()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(4, "W.A,W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            Step(5, "W.C", Stepped(WorkerContract.OutcomeSurvived))
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Units([0, 1], [2]),
            1,
            Certified(4, 0, 1),
            Certified(5, 2)
        );

        await Assert.That(execution.Verdict(4)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(5)).IsEqualTo(new MutantVerdict.Survived());
        await Assert
            .That(Steps(execution))
            .IsEquivalentTo(
                [
                    "observe:-1:W.A,W.B",
                    "observe:4:W.A,W.B",
                    "plain:-1:W.A,W.B",
                    "observe:-1:W.C",
                    "observe:5:W.C",
                ],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    /// <summary>walker を複数にしても、計画を分けた各 walker が全ての単位をたどり、それぞれの変異を確定すること</summary>
    [Test]
    public async Task Parallel_walkers_each_walk_the_whole_order_for_their_own_mutants()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(7, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(8, "W.C", Stepped(WorkerContract.OutcomeSurvived))
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            2,
            Certified(7, 0),
            Certified(8, 2)
        );

        await Assert.That(execution.Verdict(7)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(8)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedRuns()).IsEmpty();
        var walkers = execution
            .Calls.Where(call => call.Request == "step")
            .GroupBy(call => call.Pid)
            .ToArray();
        await Assert.That(walkers.Length).IsEqualTo(2);
        await Assert
            .That(
                walkers.All(walker =>
                    walker
                        .Where(call => call.MutantId == -1)
                        .DistinctBy(call => string.Join(",", call.TestIds))
                        .Count() == 3
                )
            )
            .IsTrue();
    }

    /// <summary>後の位置で変わりうる扱いが残っていなければ、残りの単位を走らせず、捨てた worker を開き直さずに終えること</summary>
    [Test]
    public async Task A_walk_with_nothing_left_to_settle_ends_without_another_worker()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            Step(
                2,
                "W.B",
                Stepped(WorkerContract.OutcomeSurvived, changes: "Target:Registry.Items")
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(1, 0),
            Certified(2, 1)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(0);
        await Assert
            .That(Steps(execution))
            .IsEquivalentTo(
                [
                    "observe:-1:W.A",
                    "observe:1:W.A",
                    "plain:-1:W.A",
                    "observe:-1:W.B",
                    "observe:2:W.B",
                ],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }
}
