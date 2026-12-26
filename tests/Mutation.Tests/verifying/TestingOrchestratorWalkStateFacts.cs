using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行での、状態の変化に応じた変異の扱いの検査</summary>
public sealed class TestingOrchestratorWalkStateFacts
{
    /// <summary>不活性の実行で状態を変える被覆テストの変異を、事前状態を揃えられないので新規 process で検査すること</summary>
    [Test]
    public async Task A_covering_test_that_changes_state_sends_its_mutants_to_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(-1, "W.B", Stepped(WorkerContract.OutcomeSurvived, reached: false, changes: "Target:Cache.Entries")),
            ScriptedWorkerRun.IsolatedAnswer(3, new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(3, 1));

        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([3]);
        await Assert.That(Steps(execution)).DoesNotContain("observe:3:W.B");
    }

    /// <summary>状態を変える被覆テストでは変異を走らせず、後の被覆テストが失敗すればその単位だけを、失敗しなければ走らせていないテストを、新規 process で先に試すこと</summary>
    [Test]
    public async Task A_covering_test_that_changes_state_makes_a_fresh_process_confirm_a_later_failure()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(-1, "W.B", Stepped(WorkerContract.OutcomeSurvived, reached: false, changes: "Target:Cache.Entries")),
            Step(1, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            Step(2, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.SubsetAnswer(1, "W.C", new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.C", 1, 1, true)),
            ScriptedWorkerRun.SubsetAnswer(-1, "W.C", new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false)),
            ScriptedWorkerRun.SubsetAnswer(2, "W.B", new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true)),
            ScriptedWorkerRun.SubsetAnswer(-1, "W.B", new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false))
        );
        var plan = Certified(2, 1, 2);
        var certified = (MutantExecution.Certified)plan.Execution;
        var likely = new MutantExecution.Isolated(certified.Observers, certified.Fallback.BudgetMs);

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1,
            Certified(1, 1, 2),
            plan with { Execution = certified with { Fallback = certified.Fallback with { Likely = likely } } });

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.IsolatedRuns().Select(call => $"{call.MutantId}:{string.Join(",", call.TestIds)}").ToArray())
            .IsEquivalentTo(["1:W.C", "-1:W.C", "2:W.B", "-1:W.B"]);
        await Assert.That(Steps(execution)).DoesNotContain("observe:1:W.B");
        await Assert.That(Steps(execution)).DoesNotContain("observe:2:W.B");
    }

    /// <summary>不活性の実行で第三者の library の状態が変わった単位から後の失敗を、そのまま検出とせず、その単位を先に試す新規 process で確かめること</summary>
    [Test]
    public async Task A_failure_in_a_changed_library_state_is_confirmed_in_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(-1, "W.B", Stepped(WorkerContract.OutcomeSurvived, reached: false, libraryChanges: "Library:Pool.Items")),
            Step(1, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            Step(3, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            ScriptedWorkerRun.SubsetAnswer(1, "W.B", new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true)),
            ScriptedWorkerRun.SubsetAnswer(-1, "W.B", new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false)),
            ScriptedWorkerRun.SubsetAnswer(2, "W.C", new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)),
            ScriptedWorkerRun.IsolatedAnswer(2, new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(1, 1), Certified(2, 1, 2), Certified(3, 2));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.IsolatedMutants().Where(mutant => mutant >= 0).Distinct()).IsEquivalentTo([1, 2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(0);
    }

    /// <summary>不活性の実行で第三者の library の状態を変える被覆テストの後も生き残った変異を、新規 process の全件検査で確かめること</summary>
    [Test]
    public async Task A_survival_in_a_changed_library_state_is_rechecked_in_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(-1, "W.B", Stepped(WorkerContract.OutcomeSurvived, reached: false, libraryChanges: "Library:Pool.Items")),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Pool.Items")),
            Step(2, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(2, new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(2, 1, 2));

        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(0);
    }

    /// <summary>不活性の実行では変わらない library の状態を変異が変えれば、その状態を後の変異に見せずに worker を作り直し、生き残ったその変異を新規 process で検査すること</summary>
    [Test]
    public async Task A_mutant_that_alone_changes_library_state_is_rechecked_and_its_worker_replaced()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Settings.Strict")),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(1, new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(1, 0), Certified(2, 1));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
    }

    /// <summary>状態を戻さない変異を新規 process に回し、worker を作り直して同じ位置から続け、その位置で成功を確かめた変異を繰り返さないこと</summary>
    [Test]
    public async Task A_mutant_that_leaves_state_changed_is_isolated_and_the_walk_resumes_in_a_new_worker()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(4, "W.A", Stepped(WorkerContract.OutcomeSurvived, changes: "Target:Registry.Items")),
            Step(5, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(5, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(4, new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 2, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(5, 0, 1), Certified(4, 0));

        await Assert.That(execution.Verdict(4)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(5)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        var walkers = execution.Calls.Where(call => call.Request == "step").Select(call => call.Pid).Distinct().ToArray();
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
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived, changes: "Target:Registry.Items")),
            Step(-1, "W.C|without:W.A", Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.C")),
            Step(3, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(2, new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(1, 0), Certified(2, 1), Certified(3, 2));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(2);
        await Assert.That(Steps(execution)).IsEquivalentTo(
            ["observe:-1:W.A", "observe:1:W.A", "observe:-1:W.B", "observe:2:W.B",
                "plain:-1:W.B", "observe:-1:W.C",
                "plain:-1:W.A", "plain:-1:W.B", "observe:-1:W.C", "observe:3:W.C"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>作り直した worker で、状態を変える位置を省かずにたどり直すこと</summary>
    [Test]
    public async Task A_replaced_worker_replays_the_positions_that_change_state()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(-1, "W.A", Stepped(WorkerContract.OutcomeSurvived, reached: false, libraryChanges: "Library:Pool.Items")),
            Step(1, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B", changes: "Target:Registry.Items")),
            Step(3, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            ScriptedWorkerRun.SubsetAnswer(1, "W.A", new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)),
            ScriptedWorkerRun.SubsetAnswer(-1, "W.A", new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(1, 0), Certified(2, 1), Certified(3, 1));

        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1, -1]);
        await Assert.That(Steps(execution).Count(step => step == "observe:-1:W.A")).IsEqualTo(2);
    }

    /// <summary>単位の結果が変異の判定を証明しない一歩では、その場で判定せず、変異を新規 process で検査し、後の変異は順をたどって判定すること</summary>
    /// <param name="outcome">一歩の結末</param>
    /// <param name="reached">単位が変異へ到達したか</param>
    /// <param name="failed">失敗したテスト。無ければ不在</param>
    [Test]
    [Arguments(WorkerContract.OutcomeHitLimit, true, null)]
    [Arguments(WorkerContract.OutcomeSurvived, false, null)]
    [Arguments(WorkerContract.OutcomeKilled, true, "W.C")]
    [Arguments(WorkerContract.OutcomeKilled, true, null)]
    [Arguments("strange", true, null)]
    public async Task A_step_that_proves_nothing_sends_its_mutant_to_a_fresh_process(string outcome, bool reached, string? failed)
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(outcome, reached, failed)),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(1, new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(1, 0), Certified(2, 1));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1]);
    }

    /// <summary>順をたどる間に変異の下で成功したテストを、新規 process で先に試すテストから外すこと</summary>
    [Test]
    public async Task Tests_that_already_passed_under_the_mutant_are_not_tried_first()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(-1, "W.B", Stepped(WorkerContract.OutcomeSurvived, reached: false, changes: "Target:Cache.Entries")),
            ScriptedWorkerRun.SubsetAnswer(1, "W.B", new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true)),
            ScriptedWorkerRun.SubsetAnswer(-1, "W.B", new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false))
        );
        var plan = Certified(1, 0, 1);
        var certified = (MutantExecution.Certified)plan.Execution;
        var likely = new MutantExecution.Isolated(certified.Observers, certified.Fallback.BudgetMs);

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1,
            plan with { Execution = certified with { Fallback = certified.Fallback with { Likely = likely } } });

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.IsolatedRuns().Select(call => string.Join(",", call.TestIds)).Distinct().ToArray()).IsEquivalentTo(["W.B"]);
    }
}
