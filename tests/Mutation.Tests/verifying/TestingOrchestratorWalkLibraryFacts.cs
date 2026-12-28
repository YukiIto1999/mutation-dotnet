using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行での、第三者の library の状態の変化に応じた変異と worker の扱いの検査</summary>
public sealed class TestingOrchestratorWalkLibraryFacts
{
    /// <summary>不活性の実行で第三者の library の状態が変わった単位から後の失敗を、そのまま検出とせず、その単位を先に試す新規 process で確かめること</summary>
    [Test]
    public async Task A_failure_in_a_changed_library_state_is_confirmed_in_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                -1,
                "W.B",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    reached: false,
                    libraryChanges: "Library:Pool.Items"
                )
            ),
            Step(1, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            Step(3, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            ScriptedWorkerRun.SubsetAnswer(
                1,
                "W.B",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                -1,
                "W.B",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                2,
                "W.C",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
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
            Certified(1, 1),
            Certified(2, 1, 2),
            Certified(3, 2)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert
            .That(execution.IsolatedMutants().Where(mutant => mutant >= 0).Distinct())
            .IsEquivalentTo([1, 2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(0);
    }

    /// <summary>不活性の実行で第三者の library の状態を変える被覆テストの後も生き残った変異を、新規 process の全件検査で確かめ、変異によらないその変化では worker を作り直さないこと</summary>
    [Test]
    public async Task A_survival_in_a_changed_library_state_is_rechecked_in_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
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
                Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Pool.Items")
            ),
            Step(2, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            Step(3, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            ScriptedWorkerRun.IsolatedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(2, 1, 2),
            Certified(3, 2)
        );

        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(0);
    }

    /// <summary>新規 process に回した理由に、変異が変えた第三者の library の状態の名前を先頭の三つまで挙げること</summary>
    [Test]
    public async Task The_reason_names_the_first_three_library_states_the_mutant_changed()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                3,
                "W.B",
                Stepped(WorkerContract.OutcomeSurvived) with
                {
                    LibraryChanges = ["Library:A.X", "Library:B.X", "Library:C.X", "Library:D.X"],
                }
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                3,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)
            )
        );

        var (_, progress) = await run.ExecuteWalkReportingAsync(
            Roster,
            Walk(0, 1, 2),
            Certified(3, 1)
        );

        await Assert
            .That(progress.OfType<RunProgress.WalkIsolated>().Single().Reasons.Single().Reason)
            .IsEqualTo(
                "the mutant changed the state of a third-party library reached from Library:A.X, Library:B.X, Library:C.X"
            );
    }
}
