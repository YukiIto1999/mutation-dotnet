using Mutation.Domain;
using CsCheck;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class MutantSchedulerFacts
{
    /// <summary>strict は被覆にかかわらず全変異を、発見した全テストを発見の順に並べた新規 host の計画にし、即時の未被覆を出さないこと</summary>
    [Test]
    public void Strict_plans_every_mutant_in_a_fresh_host_over_the_whole_roster_in_discovery_order()
    {
        var generator = Gen.Select(
            Gen.Int[0, 20].List[0, 20],
            Gen.Int[1, 8],
            Gen.Bool,
            (covered, testCount, inStatic) => (covered, testCount, inStatic)
        );
        generator.Sample(input =>
        {
            var mutants = Enumerable.Range(0, 20).Select(id => Mutant(id, input.inStatic && id % 3 == 0)).ToArray();
            var tests = Passing(input.testCount).Select(t => t with { BaselineMs = input.testCount - t.Index.Value }).ToArray();
            var outcome = Plan(mutants, Profile(tests, Coverage(Map(input.covered, input.testCount))), Strict);
            var discovery = Enumerable.Range(0, input.testCount).Select(i => new TestIndex(i)).ToArray();
            return outcome.NoCoverageMutants.Count == 0
                && outcome.UnjudgedMutants.Count == 0
                && outcome.Plans.Select(p => p.MutantId.Value).SequenceEqual(Enumerable.Range(0, 20))
                && outcome.Plans.All(p => p.Execution is MutantExecution.Isolated isolated && isolated.TestOrder.SequenceEqual(discovery));
        });
    }

    /// <summary>独立性を確認した場合も行列要求と隔離への復帰で欠けてはならないテスト名簿</summary>
    [Test]
    public async Task Independent_selection_keeps_the_full_roster_for_fallback_and_for_a_requested_matrix()
    {
        var mutants = new[] { Mutant(0, inStatic: false), Mutant(1, inStatic: false) };
        var basis = Profile(Passing(3), Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [2] }))
            with { IndependenceFingerprint = "verified-test-and-target" };
        var selected = Plan(mutants, basis, Strict);
        var execution = selected.Plans.Single().Execution;
        await Assert.That(execution.ResidentSlice.TestOrder.SequenceEqual(Order(2))).IsTrue();
        await Assert.That(execution.ToIsolated().IsolatedSlice.TestOrder.SequenceEqual(Order(0, 1, 2))).IsTrue();
        await Assert.That(selected.NoCoverageMutants.Single().Value).IsEqualTo(1);
        var matrix = Plan(mutants, basis, Strict with { DetectionMatrix = true });
        await Assert.That(matrix.NoCoverageMutants).IsEmpty();
        await Assert.That(matrix.Plans.Count).IsEqualTo(2);
        await Assert.That(matrix.Plans.All(p => p.Execution is MutantExecution.Isolated i && i.TestOrder.SequenceEqual(Order(0, 1, 2)))).IsTrue();
    }

    /// <summary>strict の予算が発見した全テストの所要時間の和から決まること</summary>
    [Test]
    public async Task Strict_budget_covers_the_whole_roster()
    {
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "a", 30, BaselinePassed: true),
            new TestCaseInfo(new TestIndex(1), "b", 10, BaselinePassed: true),
        };
        var outcome = Plan([Mutant(0, inStatic: false)], Profile(tests, Coverage(new Dictionary<int, IReadOnlyList<int>>())), Strict);
        await Assert.That(outcome.Plans.Single().Execution.IsolatedSlice.BudgetMs).IsEqualTo(((30d + 10d) * 2) + 2000);
    }

    /// <summary>strict が新規 host での到達の観測による未被覆を、基準実行のどの観測にも現れなかった変異にだけ許すこと</summary>
    /// <remarks>連番 0 は被覆なし、1 はテストが被覆、2 は境界外で観測、3 は static 初期化を引き起こしたテストを持つ</remarks>
    [Test]
    public async Task Strict_allows_no_coverage_only_for_mutants_the_baseline_never_observed()
    {
        var mutants = Enumerable.Range(0, 4).Select(id => Mutant(id, inStatic: false)).ToArray();
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(1)] = [new TestIndex(0)] },
            new HashSet<MutantId> { new MutantId(2) },
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(3)] = [new TestIndex(0)] }
        );
        var outcome = Plan(mutants, Profile(Passing(1), coverage), Strict);
        await Assert.That(outcome.Plans.Select(p => p.NoCoverageIfUnreached).ToArray()).IsEquivalentTo([true, false, false, false]);
    }

    /// <summary>strict の static 除外が source 上の static 文脈の変異だけを外し、境界外で観測された変異は実行すること</summary>
    [Test]
    public async Task Strict_exclusion_follows_the_source_static_context_not_the_coverage()
    {
        var mutants = new[] { Mutant(0, inStatic: true), Mutant(1, inStatic: false) };
        var coverage = new CoverageMap(new Dictionary<MutantId, IReadOnlyList<TestIndex>>(), new HashSet<MutantId> { new MutantId(1) }, null);
        var outcome = Plan(mutants, Profile(Passing(1), coverage), Strict with { ExcludeStatic = true });
        await Assert.That(outcome.ExcludedStaticMutants.Select(id => id.Value).ToArray()).IsEquivalentTo([0]);
        await Assert.That(outcome.Plans.Select(p => p.MutantId.Value).ToArray()).IsEquivalentTo([1]);
    }

    /// <summary>strict が、発見した全テストに成功しなかった基準実行では何も実行せず、理由付きの未判定にすること</summary>
    [Test]
    public async Task Strict_leaves_every_mutant_unjudged_when_the_baseline_did_not_pass_every_test()
    {
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "broken", 10, BaselinePassed: false),
            new TestCaseInfo(new TestIndex(1), "green", 20, BaselinePassed: true),
        };
        var mutants = new[] { Mutant(0, inStatic: false), Mutant(1, inStatic: true) };
        var outcome = Plan(mutants, Profile(tests, Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [1] })), Strict);
        await Assert.That(outcome.Plans).IsEmpty();
        await Assert.That(outcome.UnjudgedMutants.Keys.Select(id => id.Value).Order().ToArray()).IsEquivalentTo([0, 1]);
        await Assert.That(outcome.UnjudgedMutants.Values.All(cause => cause is UnjudgedCause.RunnerFailure)).IsTrue();
    }

    /// <summary>前回の検出テストを先に回す指定は review でだけ受け付け、strict では構築を拒むこと</summary>
    [Test]
    public async Task Prior_killers_first_is_rejected_outside_review()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Task.FromResult(new ExecutionSettings(1, false, false, false, VerificationMode.Strict, PriorKillersFirst: true))
        );
        await Assert.That(ReviewWithPriorKillers.PriorKillersFirst).IsTrue();
    }

    /// <summary>既定の方式が strict で、方式とテストの順序の指定が再利用の同一性へ畳む名前を分けること</summary>
    [Test]
    public async Task Strict_is_the_default_and_each_policy_has_its_own_name()
    {
        var policies = new[]
        {
            new ExecutionSettings(1, false, false, false),
            Review,
            ReviewWithPriorKillers,
        }.Select(settings => settings.Policy).ToArray();
        await Assert.That(new ExecutionSettings(1, false, false, false).Mode).IsEqualTo(VerificationMode.Strict);
        await Assert.That(policies.Distinct().Count()).IsEqualTo(3);
    }

    private static ExecutionSettings Strict { get; } = new(1, false, false, false);

}
