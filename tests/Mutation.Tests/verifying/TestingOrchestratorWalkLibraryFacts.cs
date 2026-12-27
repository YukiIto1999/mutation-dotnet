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
