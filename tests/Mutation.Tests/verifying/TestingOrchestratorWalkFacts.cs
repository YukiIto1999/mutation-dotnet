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

    /// <summary>変異を走らせた worker で後の不活性のテストが失敗すれば、確定した生存も取り下げて新規 process で検査し、新しい worker で同じ位置から続けること。検出は直後の対照で裏付けたので残す</summary>
    [Test]
    public async Task A_later_inert_failure_withdraws_every_survival_of_that_worker()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(4, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            Step(
                -1,
                "W.B|after:1",
                Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.B")
            ),
            Step(3, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 2, 1, true)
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
            Certified(2, 0, 2),
            Certified(3, 1),
            Certified(4, 0)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(4)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1, 2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        await Assert
            .That(Steps(execution))
            .IsEquivalentTo(
                [
                    "observe:-1:W.A",
                    "observe:2:W.A",
                    "observe:1:W.A",
                    "observe:4:W.A",
                    "plain:-1:W.A",
                    "observe:-1:W.B",
                    "observe:-1:W.B",
                    "observe:3:W.B",
                    "plain:-1:W.C",
                ],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    /// <summary>不活性で繰り返しても失敗する単位の検出を採らず、その位置の変異だけを新規 process で検査し、次の位置を新しい worker で続けること</summary>
    [Test]
    public async Task A_kill_by_a_test_that_does_not_repeat_is_checked_in_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            Step(
                -1,
                "W.B|after:2",
                Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.B")
            ),
            Step(3, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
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
            Certified(2, 1),
            Certified(3, 2)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
    }

    /// <summary>不活性のテストが失敗して順をたどれなければ、未決の変異を新規 process で検査すること</summary>
    [Test]
    public async Task A_failing_inert_test_stops_the_walk_and_isolates_the_undecided_mutants()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(-1, "W.A", Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.A")),
            ScriptedWorkerRun.IsolatedAnswer(
                6,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(6, 1));

        await Assert.That(execution.Verdict(6)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([6]);
    }
}
