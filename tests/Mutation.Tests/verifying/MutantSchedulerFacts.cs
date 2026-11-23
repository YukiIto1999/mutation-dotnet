using Mutation.Domain;
using CsCheck;

using TUnit.Core;

namespace Mutation.Tests;

/// <summary>変異実行計画の純粋計算の検査</summary>
public sealed partial class MutantSchedulerFacts
{
    /// <summary>review の被覆テストの所要時間昇順での並び</summary>
    [Test]
    public async Task Covered_tests_are_ordered_by_baseline_duration_in_review()
    {
        var mutants = new[] { Mutant(0, inStatic: false) };
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "slow", 300, BaselinePassed: true),
            new TestCaseInfo(new TestIndex(1), "fast", 10, BaselinePassed: true),
            new TestCaseInfo(new TestIndex(2), "mid", 100, BaselinePassed: true),
        };
        var coverage = Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [0, 1, 2] });
        var outcome = Plan(mutants, Profile(tests, coverage), Review);
        var execution = (MutantExecution.Resident)outcome.Plans[0].Execution;
        await Assert.That(execution.TestOrder.SequenceEqual(Order(1, 2, 0))).IsTrue();
    }

    /// <summary>review での baseline で失敗したテストの選択からの除外</summary>
    [Test]
    public async Task Failing_baseline_tests_are_excluded_in_review()
    {
        var mutants = new[] { Mutant(0, inStatic: false) };
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "broken", 10, BaselinePassed: false),
            new TestCaseInfo(new TestIndex(1), "green", 20, BaselinePassed: true),
        };
        var coverage = Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [0, 1] });
        var outcome = Plan(mutants, Profile(tests, coverage), Review);
        var execution = (MutantExecution.Resident)outcome.Plans[0].Execution;
        await Assert.That(execution.TestOrder.SequenceEqual(Order(1))).IsTrue();
    }

    /// <summary>review の static 文脈の変異への全 passing テストと分離の割り当て</summary>
    [Test]
    public async Task Static_mutants_get_isolation_and_all_passing_tests_in_review()
    {
        var mutants = new[] { Mutant(0, inStatic: true) };
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "a", 30, BaselinePassed: true),
            new TestCaseInfo(new TestIndex(1), "b", 10, BaselinePassed: true),
        };
        var outcome = Plan(mutants, Profile(tests, Coverage(new Dictionary<int, IReadOnlyList<int>>())), Review);
        var execution = (MutantExecution.Isolated)outcome.Plans[0].Execution;
        await Assert.That(execution.TestOrder.SequenceEqual(Order(1, 0))).IsTrue();
        await Assert.That(outcome.Plans[0].NoCoverageIfUnreached).IsFalse();
    }

    /// <summary>review で static 初期化中に hit し通常の被覆も持つ変異は、共有ホストで先に試し生存時に隔離する計画になること</summary>
    [Test]
    public async Task Static_hit_mutants_with_regular_coverage_are_isolated_only_on_survival_in_review()
    {
        var mutants = new[] { Mutant(0, inStatic: false) };
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "a", 30, BaselinePassed: true),
            new TestCaseInfo(new TestIndex(1), "b", 10, BaselinePassed: true),
        };
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(0)] = [new TestIndex(0)] },
            new HashSet<MutantId> { new MutantId(0) },
            null
        );
        var plan = Plan(mutants, Profile(tests, coverage), Review).Plans[0];
        var execution = (MutantExecution.ResidentThenIsolated)plan.Execution;
        await Assert.That(execution.ResidentOrder.SequenceEqual(Order(0))).IsTrue();
        await Assert.That(execution.IsolatedOrder.SequenceEqual(Order(0, 1))).IsTrue();
    }

    /// <summary>review の static 除外の指定で隔離が要る変異だけが対象外になること</summary>
    [Test]
    public async Task Exclude_static_drops_only_isolation_requiring_mutants_in_review()
    {
        var mutants = new[] { Mutant(0, inStatic: true), Mutant(1, inStatic: false) };
        var tests = new[] { new TestCaseInfo(new TestIndex(0), "a", 10, BaselinePassed: true) };
        var coverage = Coverage(new Dictionary<int, IReadOnlyList<int>> { [1] = [0] });
        var outcome = Plan(mutants, Profile(tests, coverage), Review with { ExcludeStatic = true });
        await Assert.That(outcome.ExcludedStaticMutants.SequenceEqual([new MutantId(0)])).IsTrue();
        await Assert.That(outcome.Plans.Select(p => p.MutantId).SequenceEqual([new MutantId(1)])).IsTrue();
    }

    /// <summary>review の全変異の計画か被覆なしのどちらかへの必ずの分類</summary>
    [Test]
    public void Every_mutant_lands_in_exactly_one_bucket_in_review()
    {
        var generator = Gen.Select(
            Gen.Int[0, 20].List[0, 20],
            Gen.Int[1, 8],
            (covered, testCount) => (covered, testCount)
        );
        generator.Sample(input =>
        {
            var mutants = Enumerable.Range(0, 20).Select(id => Mutant(id, inStatic: false)).ToArray();
            var tests = Passing(input.testCount);
            var outcome = Plan(mutants, Profile(tests, Coverage(Map(input.covered, input.testCount))), Review);
            var planned = outcome.Plans.Select(p => p.MutantId);
            var all = planned.Concat(outcome.NoCoverageMutants).Select(id => id.Value).Order().ToArray();
            return all.SequenceEqual(Enumerable.Range(0, 20));
        });
    }

    /// <summary>前回の検出テストを先に回す指定が、その識別子のテストを被覆の先頭に移し、被覆の集合は変えないこと</summary>
    [Test]
    public async Task Prior_killer_moves_to_the_front_without_changing_the_covering_set()
    {
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "fast", 10, BaselinePassed: true),
            new TestCaseInfo(new TestIndex(1), "slow", 300, BaselinePassed: true),
            new TestCaseInfo(new TestIndex(2), "outside", 1, BaselinePassed: true),
        };
        var coverage = Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [0, 1], [1] = [0, 1] });
        var killers = new Dictionary<MutantId, string> { [new MutantId(0)] = "id-1", [new MutantId(1)] = "id-2" };
        var outcome = MutantScheduler.Plan(
            [Mutant(0, inStatic: false), Mutant(1, inStatic: false)],
            Profile(tests, coverage),
            ReviewWithPriorKillers,
            killers
        );
        await Assert.That(outcome.Plans[0].Execution.ResidentSlice.TestOrder.SequenceEqual(Order(1, 0))).IsTrue();
        await Assert.That(outcome.Plans[1].Execution.ResidentSlice.TestOrder.SequenceEqual(Order(0, 1))).IsTrue();
    }

    /// <summary>前回の検出テストを先に回す指定が無ければ、記録があっても順序を変えないこと</summary>
    [Test]
    public async Task Prior_killers_are_ignored_without_the_opt_in()
    {
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "fast", 10, BaselinePassed: true),
            new TestCaseInfo(new TestIndex(1), "slow", 300, BaselinePassed: true),
        };
        var coverage = Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [0, 1] });
        var outcome = MutantScheduler.Plan(
            [Mutant(0, inStatic: false)],
            Profile(tests, coverage),
            Review,
            new Dictionary<MutantId, string> { [new MutantId(0)] = "id-1" }
        );
        await Assert.That(outcome.Plans[0].Execution.ResidentSlice.TestOrder.SequenceEqual(Order(0, 1))).IsTrue();
    }

    private static ExecutionSettings Review { get; } = new(1, false, false, false, VerificationMode.Review);

    private static ExecutionSettings ReviewWithPriorKillers { get; } =
        new(1, false, false, false, VerificationMode.Review, PriorKillersFirst: true);

    private static SchedulingOutcome Plan(IReadOnlyList<Mutant> mutants, BaselineProfile baseline, ExecutionSettings execution) =>
        MutantScheduler.Plan(mutants, baseline, execution, new Dictionary<MutantId, string>());

    private static BaselineProfile Profile(IReadOnlyList<TestCaseInfo> tests, CoverageMap coverage) =>
        new(tests, new TestRoster(tests.Select(t => $"id-{t.Index.Value}").ToArray(), tests.Select(_ => 0L).ToArray()), coverage);

    private static TestCaseInfo[] Passing(int count) =>
        Enumerable.Range(0, count).Select(i => new TestCaseInfo(new TestIndex(i), $"t{i}", i, BaselinePassed: true)).ToArray();

    private static Dictionary<int, IReadOnlyList<int>> Map(IReadOnlyList<int> covered, int testCount) =>
        covered
            .Select((mutantId, index) => (mutantId, test: index % testCount))
            .GroupBy(pair => pair.mutantId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<int>)group.Select(p => p.test).Distinct().ToArray());

    private static Mutant Mutant(int id, bool inStatic) =>
        new(new MutantId(id), "op", "file.cs", new SourceSpan(1, 1, 1, 2), "a + b", "a - b", inStatic);

    private static TestIndex[] Order(params int[] indexes) => indexes.Select(i => new TestIndex(i)).ToArray();

    private static CoverageMap Coverage(IReadOnlyDictionary<int, IReadOnlyList<int>> map) =>
        new(
            map.ToDictionary(
                pair => new MutantId(pair.Key),
                pair => (IReadOnlyList<TestIndex>)pair.Value.Select(i => new TestIndex(i)).ToArray()
            ),
            new HashSet<MutantId>(),
            null
        );
}
