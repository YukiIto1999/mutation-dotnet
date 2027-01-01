using Mutation.Domain;
using Mutation.Protocol;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行で不活性のテストが失敗したときにその worker の判定を新規 process で確かめ直す境界の検査</summary>
public sealed class TestingOrchestratorWalkInertFailureFacts
{
    /// <summary>
    /// 変異を走らせた worker で後の不活性のテストが失敗すれば確定した生存も取り下げて新規 process で検査し新しい worker で同じ位置から続けること
    /// 検出は直後の対照で裏付けたので残すこと
    /// </summary>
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

    /// <summary>不活性で繰り返しても失敗する単位の検出を採らずその位置の変異だけを新規 process で検査し次の位置を新しい worker で続けること</summary>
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

    /// <summary>不活性のテストが失敗して順をたどれなければ未決の変異を新規 process で検査すること</summary>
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
