using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class MutantSchedulerFacts
{
    /// <summary>証明付き共有実行を妨げる性質を一つでも持つ変異は、被覆するテストがあっても新規 process に回すこと</summary>
    /// <remarks>
    /// 全変異をテスト 0 が被覆する。連番 0 は妨げなし、1 は source 上の static 文脈、2 は fixture を共有するテスト 1 も被覆、
    /// 3 はテストの外でも到達、4 は static 初期化を引き起こしたテストを持つ
    /// </remarks>
    [Test]
    public async Task Each_single_obstacle_to_certification_forces_a_fresh_process()
    {
        var mutants = new[] { Mutant(0, false), Mutant(1, true), Mutant(2, false), Mutant(3, false), Mutant(4, false) };
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>
            {
                [new MutantId(0)] = Order(0),
                [new MutantId(1)] = Order(0),
                [new MutantId(2)] = Order(0, 1),
                [new MutantId(3)] = Order(0),
                [new MutantId(4)] = Order(0),
            },
            Ids(3),
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(4)] = Order(0) }
        );
        var profile = Walked(Passing(2), coverage);
        profile = profile with { Walk = profile.Walk! with { SharedFixture = new HashSet<TestIndex> { new(1) } } };

        var outcome = Plan(mutants, profile, Strict);

        await Assert.That(outcome.Plans.Select(plan => plan.Execution is MutantExecution.Certified).SequenceEqual([true, false, false, false, false])).IsTrue();
    }

    /// <summary>同じ単位の被覆テストを、観測の順によらず連番の順に走らせること</summary>
    [Test]
    public async Task Certified_observers_within_a_unit_follow_the_roster_order()
    {
        var profile = Walked(Passing(2), Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [1, 0] }));
        profile = profile with { Walk = profile.Walk! with { Units = [[new(0), new(1)]] } };

        var execution = (MutantExecution.Certified)Plan([Mutant(0, false)], profile, Strict).Plans.Single().Execution;

        await Assert.That(execution.Observers.SequenceEqual(Order(0, 1))).IsTrue();
    }

    /// <summary>先に試すテストを、全名簿の所要時間が下限ちょうど、選んだ合計が上限ちょうどでも添え、部分だけの実行と示すこと</summary>
    [Test]
    public async Task Likely_tests_are_tried_at_the_exact_duration_limits()
    {
        var profile = Walked(Lasting(2500, 2500), Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [0] }));

        var likely = Plan([Mutant(0, false)], profile, Strict).Plans.Single().Execution.ToIsolated().Likely;

        await Assert.That(likely!.TestOrder.SequenceEqual(Order(0))).IsTrue();
        await Assert.That(likely.Partial).IsTrue();
    }

    /// <summary>単位の長さを最も長い一件でなく全件の和で測り、上限を超える単位を先に試さないこと</summary>
    [Test]
    public async Task A_unit_whose_tests_together_exceed_the_limit_is_not_tried_first()
    {
        var profile = Walked(Lasting(3000, 3000, 2000, 2000), Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [0] }));
        profile = profile with { Walk = profile.Walk! with { Units = [[new(0), new(1)], [new(2)], [new(3)]] } };

        await Assert.That(Plan([Mutant(0, false)], profile, Strict).Plans.Single().Execution.ToIsolated().Likely).IsNull();
    }

    /// <summary>source 上の static 文脈とテストの外での到達のどちらか一方だけでも、同じ file の変異を通るテストを先に試すこと</summary>
    /// <remarks>連番 0 はテスト 0 が被覆、1 は static 文脈でテスト 1 が被覆、2 はテストの外でだけ到達</remarks>
    [Test]
    public async Task Static_context_or_ambient_reach_alone_adds_the_tests_of_the_same_file()
    {
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(0)] = Order(0), [new MutantId(1)] = Order(1) }, Ids(2), null);

        var outcome = Plan([Mutant(0, false), Mutant(1, true), Mutant(2, false)], Walked(Lasting(2500, 2500, 2500, 2500), coverage), Strict);

        var likely = outcome.Plans.Select(plan => plan.Execution.ToIsolated().Likely).ToArray();
        await Assert.That(likely[0]!.TestOrder.SequenceEqual(Order(0))).IsTrue();
        await Assert.That(likely[1]!.TestOrder.SequenceEqual(Order(0, 1))).IsTrue();
        await Assert.That(likely[2]!.TestOrder.SequenceEqual(Order(0, 1))).IsTrue();
    }

    /// <summary>長さの等しい単位を、観測の順によらず直列の対照の順に先に試すこと</summary>
    [Test]
    public async Task Equally_long_likely_units_keep_the_walk_order()
    {
        var profile = Walked(Lasting(2500, 2500, 2500, 2500), Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [1, 0] }));

        var likely = Plan([Mutant(0, false)], profile, Strict).Plans.Single().Execution.ToIsolated().Likely;

        await Assert.That(likely!.TestOrder.SequenceEqual(Order(0, 1))).IsTrue();
    }

    /// <summary>review の static 文脈の変異で、初期化を引き起こしたテスト、被覆テスト、同じ file のテスト、残りの順に走らせること</summary>
    [Test]
    public async Task Static_mutants_run_the_closest_tests_first_in_review()
    {
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(0)] = Order(1), [new MutantId(1)] = Order(2) },
            Ids(0),
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(0)] = Order(0) }
        );

        var outcome = Plan([Mutant(0, true), Mutant(1, false)], Profile(Lasting(400, 300, 200, 100), coverage), Review);

        await Assert.That(outcome.Plans[0].Execution.IsolatedSlice.TestOrder.SequenceEqual(Order(0, 1, 2, 3))).IsTrue();
    }

    /// <summary>review で走らせる成功テストが一件もない static 文脈の変異を、計画でなく被覆なしにすること</summary>
    [Test]
    public async Task Static_mutants_without_any_passing_test_have_no_coverage_in_review()
    {
        var tests = new[] { new TestCaseInfo(new TestIndex(0), "broken", 10, BaselinePassed: false) };

        var outcome = Plan([Mutant(0, true)], Profile(tests, Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [0] })), Review);

        await Assert.That(outcome.Plans).IsEmpty();
        await Assert.That(outcome.NoCoverageMutants.SequenceEqual([new MutantId(0)])).IsTrue();
    }

    /// <summary>strict の基準実行がテストを発見しなかったことと失敗したことを、別の説明で伝えること</summary>
    [Test]
    public async Task Strict_explains_an_empty_roster_and_a_failing_roster_differently()
    {
        var coverage = Coverage(new Dictionary<int, IReadOnlyList<int>>());
        var broken = new[] { new TestCaseInfo(new TestIndex(0), "broken", 10, BaselinePassed: false) };

        var empty = (UnjudgedCause.RunnerFailure)Plan([Mutant(0, false)], Profile([], coverage), Strict).UnjudgedMutants[new MutantId(0)];
        var failing = (UnjudgedCause.RunnerFailure)Plan([Mutant(0, false)], Profile(broken, coverage), Strict).UnjudgedMutants[new MutantId(0)];

        await Assert.That(empty.Detail).IsNotEmpty();
        await Assert.That(failing.Detail).IsNotEmpty();
        await Assert.That(empty.Detail).IsNotEqualTo(failing.Detail);
    }

    /// <summary>指定の所要時間で成功した連番順のテスト</summary>
    private static TestCaseInfo[] Lasting(params double[] durations) =>
        Passing(durations.Length).Zip(durations, (test, ms) => test with { BaselineMs = ms }).ToArray();
}
