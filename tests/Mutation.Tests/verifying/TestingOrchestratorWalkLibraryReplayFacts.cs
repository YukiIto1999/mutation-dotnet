using Mutation.Domain;
using Mutation.Protocol;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行で変異が第三者の library の状態を変えた後の、不活性の実行の変化と変わらなかった位置を信じずにたどり直すことの検査</summary>
public sealed class TestingOrchestratorWalkLibraryReplayFacts
{
    /// <summary>変異が library の状態を変えた後の不活性の実行で変わった根を、変異によらず変わる根とみなさず、それを変えた変異の後も証明の前に worker を作り直すこと</summary>
    [Test]
    public async Task An_unmutated_run_after_a_library_change_does_not_excuse_the_changed_state()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                1,
                "W.A",
                Stepped(
                    WorkerContract.OutcomeKilled,
                    failed: "W.A",
                    libraryChanges: "Library:Settings.Strict"
                )
            ),
            Step(
                -1,
                "W.B|after:1",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    reached: false,
                    libraryChanges: "Library:Settings.Strict"
                )
            ),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            Step(
                3,
                "W.C",
                Stepped(
                    WorkerContract.OutcomeKilled,
                    failed: "W.C",
                    libraryChanges: "Library:Settings.Strict"
                )
            ),
            Step(4, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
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
            Certified(3, 2),
            Certified(4, 2)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.Verdict(4)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(2);
    }

    /// <summary>変異が library の状態を変えた後にだけ状態を変えなかった位置を、作り直した worker で省かずにたどり直すこと</summary>
    [Test]
    public async Task A_position_that_looked_steady_after_a_library_change_is_replayed()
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
            Step(
                1,
                "W.A",
                Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Settings.Strict")
            ),
            Step(1, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(1, 0, 1),
            Certified(2, 2)
        );

        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        await Assert.That(Steps(execution).Count(step => step == "observe:-1:W.B")).IsEqualTo(2);
    }
}
