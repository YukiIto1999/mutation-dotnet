using Mutation.Domain;
using Mutation.Protocol;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行で変異が第三者の library の状態を変えたとき、後の変異の証明の前に worker を作り直すかの判断の検査</summary>
public sealed class TestingOrchestratorWalkLibraryReplacementFacts
{
    /// <summary>不活性の実行では変わらない library の状態を変異が変えれば、その状態を後の変異に見せずに worker を作り直し、生き残ったその変異を新規 process で検査すること</summary>
    [Test]
    public async Task A_mutant_that_alone_changes_library_state_is_rechecked_and_its_worker_replaced()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                1,
                "W.A",
                Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Settings.Strict")
            ),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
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

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
    }

    /// <summary>変異が library の状態を変えても、後に証明できる変異がなければ worker を作り直さず、失敗する単位を同じ worker で探し続けること</summary>
    [Test]
    public async Task A_library_change_keeps_the_worker_while_no_later_mutant_can_be_certified()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                1,
                "W.A",
                Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Settings.Strict")
            ),
            Step(
                -1,
                "W.B",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    reached: false,
                    libraryChanges: "Library:Pool.Items"
                )
            ),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                2,
                "W.B",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                -1,
                "W.B",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(1, 0),
            Certified(2, 1)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert
            .That(execution.IsolatedMutants().Where(mutant => mutant >= 0).Distinct())
            .IsEquivalentTo([1, 2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(0);
    }

    /// <summary>変異が続けて library の状態を変えても、後の変異を証明する前に worker を作り直すこと</summary>
    [Test]
    public async Task Repeated_library_changes_still_replace_the_worker_before_a_certified_mutant()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                1,
                "W.A",
                Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Settings.Strict")
            ),
            Step(
                -1,
                "W.B",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    reached: false,
                    libraryChanges: "Library:Pool.Items"
                )
            ),
            Step(
                2,
                "W.B",
                Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Settings.Strict")
            ),
            Step(3, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true)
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
            Certified(2, 1),
            Certified(3, 2)
        );

        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1, 2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
    }
}
