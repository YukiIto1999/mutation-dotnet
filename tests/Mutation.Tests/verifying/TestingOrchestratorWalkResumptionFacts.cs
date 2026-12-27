using Mutation.Domain;
using Mutation.Protocol;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行で状態を戻さない変異の後に worker を作り直し、省いてよい位置だけを省いてたどり直すことの検査</summary>
public sealed class TestingOrchestratorWalkResumptionFacts
{
    /// <summary>状態を戻さない変異を新規 process に回し、worker を作り直して同じ位置から続け、その位置で成功を確かめた変異を繰り返さないこと</summary>
    [Test]
    public async Task A_mutant_that_leaves_state_changed_is_isolated_and_the_walk_resumes_in_a_new_worker()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                4,
                "W.A",
                Stepped(WorkerContract.OutcomeSurvived, changes: "Target:Registry.Items")
            ),
            Step(5, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(5, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(
                4,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 2, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(5, 0, 1),
            Certified(4, 0)
        );

        await Assert.That(execution.Verdict(4)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(5)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        var walkers = execution
            .Calls.Where(call => call.Request == "step")
            .Select(call => call.Pid)
            .Distinct()
            .ToArray();
        await Assert.That(walkers.Length).IsEqualTo(2);
        await Assert.That(Steps(execution).Count(step => step == "observe:5:W.A")).IsEqualTo(1);
        await Assert.That(Steps(execution)).Contains("observe:5:W.B");
    }

    /// <summary>作り直した worker が状態を変えない位置を省いて進み、省いたために不活性のテストが失敗すれば、順をたどれないとせず、全ての位置をたどり直して続けること</summary>
    [Test]
    public async Task A_test_that_fails_after_an_abridged_replay_makes_the_walk_replay_every_position()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(
                2,
                "W.B",
                Stepped(WorkerContract.OutcomeSurvived, changes: "Target:Registry.Items")
            ),
            Step(
                -1,
                "W.C|without:W.A",
                Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.C")
            ),
            Step(3, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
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
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(2);
        await Assert
            .That(Steps(execution))
            .IsEquivalentTo(
                [
                    "observe:-1:W.A",
                    "observe:1:W.A",
                    "observe:-1:W.B",
                    "observe:2:W.B",
                    "plain:-1:W.B",
                    "observe:-1:W.C",
                    "plain:-1:W.A",
                    "plain:-1:W.B",
                    "observe:-1:W.C",
                    "observe:3:W.C",
                ],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    /// <summary>作り直した worker で、状態を変える位置を省かずにたどり直すこと</summary>
    [Test]
    public async Task A_replaced_worker_replays_the_positions_that_change_state()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                -1,
                "W.A",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    reached: false,
                    libraryChanges: "Library:Pool.Items"
                )
            ),
            Step(1, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            Step(
                2,
                "W.B",
                Stepped(
                    WorkerContract.OutcomeKilled,
                    failed: "W.B",
                    changes: "Target:Registry.Items"
                )
            ),
            Step(3, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            ScriptedWorkerRun.SubsetAnswer(
                1,
                "W.A",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                -1,
                "W.A",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(1, 0),
            Certified(2, 1),
            Certified(3, 1)
        );

        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1, -1]);
        await Assert.That(Steps(execution).Count(step => step == "observe:-1:W.A")).IsEqualTo(2);
    }

    /// <summary>通る変異が無く状態を照合しなかった位置を、作り直した worker で省かずにたどり直すこと</summary>
    [Test]
    public async Task A_replaced_worker_replays_the_positions_that_were_never_compared()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                2,
                "W.B",
                Stepped(
                    WorkerContract.OutcomeKilled,
                    failed: "W.B",
                    changes: "Target:Registry.Items"
                )
            ),
            Step(3, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B"))
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(2, 1),
            Certified(3, 1)
        );

        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        await Assert
            .That(
                Steps(execution)
                    .Where(step => step.EndsWith("W.A", StringComparison.Ordinal))
                    .ToArray()
            )
            .IsEquivalentTo(
                ["plain:-1:W.A", "observe:-1:W.A"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }
}
