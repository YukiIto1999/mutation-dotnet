using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>直列の対照の順をたどる証明付き共有実行の境界の検査</summary>
public sealed class TestingOrchestratorWalkFacts
{
    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    private const double BudgetMs = 30_000;

    /// <summary>名簿の三件のテスト</summary>
    private static readonly string[] Ids = ["W.A", "W.B", "W.C"];

    /// <summary>三件のテストの名簿</summary>
    private static readonly TestRoster Roster = new(Ids, [10, 10, 10]);

    /// <summary>一件ずつの実行を受け付ける worker の開設</summary>
    private static readonly (string, WorkerResponse) Steppable =
        ScriptedWorkerRun.InitAnswer(ScriptedWorkerRun.SharedInitKey, new WorkerResponse.Opened { SupportsStep = true });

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

        var execution = await run.ExecuteWalkAsync(Roster, Walk(2, 0, 1), 1, Certified(1, 0), Certified(2, 2, 1));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedRuns()).IsEmpty();
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(0);
        await Assert.That(Steps(execution)).IsEquivalentTo(
            ["observe:-1:W.C", "observe:2:W.C", "observe:-1:W.A", "observe:1:W.A", "plain:-1:W.A", "observe:-1:W.B", "observe:2:W.B"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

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

    /// <summary>複数のテストを持つ単位を一歩で走らせ、単位の後のテストの失敗も検出にし、同じ単位の被覆テストで歩を重ねないこと</summary>
    [Test]
    public async Task A_class_unit_runs_its_tests_in_one_step_and_reports_the_failing_member()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(4, "W.A,W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            Step(5, "W.C", Stepped(WorkerContract.OutcomeSurvived))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Units([0, 1], [2]), 1, Certified(4, 0, 1), Certified(5, 2));

        await Assert.That(execution.Verdict(4)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(5)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(Steps(execution)).IsEquivalentTo(
            ["observe:-1:W.A,W.B", "observe:4:W.A,W.B", "plain:-1:W.A,W.B", "observe:-1:W.C", "observe:5:W.C"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>walker を複数にしても、計画を分けた各 walker が全ての単位をたどり、それぞれの変異を確定すること</summary>
    [Test]
    public async Task Parallel_walkers_each_walk_the_whole_order_for_their_own_mutants()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(7, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            Step(8, "W.C", Stepped(WorkerContract.OutcomeSurvived))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 2, Certified(7, 0), Certified(8, 2));

        await Assert.That(execution.Verdict(7)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(8)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedRuns()).IsEmpty();
        var walkers = execution.Calls.Where(call => call.Request == "step").GroupBy(call => call.Pid).ToArray();
        await Assert.That(walkers.Length).IsEqualTo(2);
        await Assert.That(walkers.All(walker => walker.Where(call => call.MutantId == -1).DistinctBy(call => string.Join(",", call.TestIds)).Count() == 3)).IsTrue();
    }

    /// <summary>状態を戻さない変異を新規 process に回し、worker を作り直して同じ位置からたどり直し、その位置で成功を確かめた変異を繰り返さないこと</summary>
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
        await Assert.That(execution.Calls.Where(call => call.Pid == walkers[1] && call.Request == "step").Select(Describe).First())
            .IsEqualTo("observe:-1:W.A");
        await Assert.That(Steps(execution).Count(step => step == "observe:5:W.A")).IsEqualTo(1);
        await Assert.That(Steps(execution)).Contains("observe:5:W.B");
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
            Step(-1, "W.B|after:1", Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.B")),
            Step(3, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(1, new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 2, 1, true)),
            ScriptedWorkerRun.IsolatedAnswer(2, new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(1, 0), Certified(2, 0, 2), Certified(3, 1), Certified(4, 0));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(4)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1, 2]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        await Assert.That(Steps(execution)).IsEquivalentTo(
            ["observe:-1:W.A", "observe:2:W.A", "observe:1:W.A", "observe:4:W.A", "plain:-1:W.A", "observe:-1:W.B",
                "plain:-1:W.A", "observe:-1:W.B", "observe:3:W.B", "plain:-1:W.C"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>不活性で繰り返しても失敗する単位の検出を採らず、その位置の変異だけを新規 process で検査すること</summary>
    [Test]
    public async Task A_kill_by_a_test_that_does_not_repeat_is_checked_in_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.B")),
            Step(-1, "W.B|after:2", Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.B")),
            Step(3, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            ScriptedWorkerRun.IsolatedAnswer(2, new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(1, 0), Certified(2, 1), Certified(3, 2));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([2]);
    }

    /// <summary>不活性のテストが失敗して順をたどれなければ、未決の変異を新規 process で検査すること</summary>
    [Test]
    public async Task A_failing_inert_test_stops_the_walk_and_isolates_the_undecided_mutants()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(-1, "W.A", Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.A")),
            ScriptedWorkerRun.IsolatedAnswer(6, new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(6, 1));

        await Assert.That(execution.Verdict(6)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([6]);
    }

    /// <summary>一件ずつの実行の台本の一件</summary>
    private static (string, WorkerResponse) Step(int mutantId, string testId, WorkerResponse answer) => ($"step:{mutantId}:{testId}", answer);

    /// <summary>一件ずつの実行の応答</summary>
    private static WorkerResponse.Stepped Stepped(string outcome, bool reached = true, string? failed = null, string? changes = null) =>
        new(outcome, 1, reached, failed is null ? [] : [failed], changes is null ? [] : [changes]);

    /// <summary>名簿の連番で被覆テストを指す証明付きの計画</summary>
    private static MutantPlan Certified(int mutantId, params int[] observers) =>
        new(new MutantId(mutantId), new MutantExecution.Certified(
            observers.Select(i => new TestIndex(i)).ToArray(), new MutantExecution.Isolated([new(0), new(1), new(2)], BudgetMs)));

    /// <summary>名簿の連番で順を指す、テスト一件ずつの単位の直列の対照の観測</summary>
    private static WalkBasis Walk(params int[] order) => Units([.. order.Select(i => new[] { i })]);

    /// <summary>名簿の連番の組で単位の順を指す直列の対照の観測</summary>
    private static WalkBasis Units(params int[][] units) =>
        new([.. units.Select(unit => (IReadOnlyList<TestIndex>)[.. unit.Select(i => new TestIndex(i))])],
            new CoverageMap(new Dictionary<MutantId, IReadOnlyList<TestIndex>>(), new HashSet<MutantId>(), null),
            Roster,
            Ids.Select((id, i) => new TestCaseInfo(new TestIndex(i), id, 1, true, id)).ToArray(),
            new HashSet<TestIndex>());

    /// <summary>受けた step の照合の指定と変異とテスト</summary>
    private static string[] Steps(ScriptedExecution execution) =>
        execution.Calls.Where(call => call.Request == "step").Select(Describe).ToArray();

    /// <summary>一件の step の記述</summary>
    private static string Describe(WorkerCall call) => $"{call.Mode}:{call.MutantId}:{string.Join(",", call.TestIds)}";
}
