using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class MutantSchedulerFacts
{
    /// <summary>直列の対照があれば到達した変異は被覆テストを対照の順に並べた証明付き計画にし証明できない変異は新規 process に回すこと</summary>
    /// <remarks>
    /// 連番 0 はどちらの対照でも不到達
    /// 連番 1 はテスト 0 と 2 が被覆
    /// 連番 2 は source 上の static 文脈
    /// 連番 3 は fixture を共有するテストだけが被覆
    /// 連番 4 は並列の一括対照でだけ到達
    /// 連番 5 は static 初期化を引き起こしたテストを持つ変異
    /// </remarks>
    [Test]
    public async Task Strict_with_a_walk_certifies_covered_mutants_and_isolates_the_unprovable()
    {
        var mutants = new[]
        {
            Mutant(0, false),
            Mutant(1, false),
            Mutant(2, true),
            Mutant(3, false),
            Mutant(4, false),
            Mutant(5, false),
        };
        var profile = ReorderedWalk();

        var outcome = Plan(mutants, profile, Strict);

        await Assert
            .That(outcome.NoCoverageMutants.Select(id => id.Value).ToArray())
            .IsEquivalentTo([0]);
        var certified = outcome.Plans.Single(plan => plan.Execution is MutantExecution.Certified);
        await Assert.That(certified.MutantId.Value).IsEqualTo(1);
        await Assert
            .That(
                ((MutantExecution.Certified)certified.Execution).Observers.SequenceEqual(
                    Order(2, 0)
                )
            )
            .IsTrue();
        await Assert
            .That(
                outcome
                    .Plans.Where(plan => plan.Execution is MutantExecution.Isolated)
                    .Select(plan => plan.MutantId.Value)
                    .ToArray()
            )
            .IsEquivalentTo([2, 3, 4, 5]);
        var matrix = Plan(mutants, profile, Strict with { DetectionMatrix = true });
        await Assert
            .That(matrix.Plans.All(plan => plan.Execution is MutantExecution.Isolated))
            .IsTrue();
    }

    /// <summary>新規 process での検査に変異を通るテストを短い順に全テストの所要時間の半分まで添え static 初期化で効く変異には同じ file の変異を通るテストを添えること</summary>
    /// <remarks>
    /// 連番 0 は全テストが被覆
    /// 連番 1 は source 上の static 文脈でどのテストにも帰属しない到達
    /// 連番 2 は最も長いテストだけが被覆
    /// </remarks>
    [Test]
    public async Task Strict_with_a_walk_tries_the_shortest_reaching_tests_first()
    {
        var mutants = new[] { Mutant(0, false), Mutant(1, true), Mutant(2, false) };
        var tests = Passing(4)
            .Zip([3000.0, 1000.0, 8000.0, 500.0], (test, ms) => test with { BaselineMs = ms })
            .ToArray();
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>
            {
                [new MutantId(0)] = Order(0, 1, 2),
                [new MutantId(2)] = Order(2),
            },
            Ids(1),
            null
        );

        var outcome = Plan(mutants, Walked(tests, coverage), Strict);

        var likely = outcome.Plans.ToDictionary(
            plan => plan.MutantId.Value,
            plan => plan.Execution.ToIsolated().Likely
        );
        await Assert.That(likely[0]!.TestOrder.SequenceEqual(Order(1, 0))).IsTrue();
        await Assert.That(likely[0]!.BudgetMs).IsEqualTo((4000 * 2) + 2000);
        await Assert.That(likely[1]!.TestOrder.SequenceEqual(Order(1, 0))).IsTrue();
        await Assert.That(likely[2]).IsNull();
        await Assert
            .That(outcome.Plans.All(plan => plan.Execution.IsolatedSlice.TestOrder.Count == 4))
            .IsTrue();
    }

    /// <summary>先に試すテストを単位ごとに選び変異を通る一件だけを単位から抜き出さず合計が上限を超える単位は選ばないこと</summary>
    /// <remarks>
    /// 連番 0 は短い単位の二件目と最も長い単位の一件が被覆
    /// 連番 1 は最も長い単位の短い一件だけが被覆
    /// </remarks>
    [Test]
    public async Task Strict_with_a_walk_tries_whole_units_first()
    {
        var tests = Passing(5)
            .Zip([3000.0, 500.0, 6000.0, 400.0, 100.0], (test, ms) => test with { BaselineMs = ms })
            .ToArray();
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>
            {
                [new MutantId(0)] = Order(1, 3),
                [new MutantId(1)] = Order(3),
            },
            Ids(),
            null
        );
        var profile = Walked(tests, coverage);
        profile = profile with
        {
            Walk = profile.Walk! with
            {
                Units =
                [
                    [new(4)],
                    [new(0), new(1)],
                    [new(2), new(3)],
                ],
            },
        };

        var outcome = Plan([Mutant(0, false), Mutant(1, false)], profile, Strict);

        var likely = outcome.Plans.ToDictionary(
            plan => plan.MutantId.Value,
            plan => plan.Execution.ToIsolated().Likely
        );
        await Assert.That(likely[0]!.TestOrder.SequenceEqual(Order(0, 1))).IsTrue();
        await Assert.That(likely[1]).IsNull();
    }

    /// <summary>process の起動に比べて短い名簿では先に試すテストを添えないこと</summary>
    [Test]
    public async Task Strict_with_a_walk_runs_a_short_roster_whole()
    {
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(0)] = Order(0) },
            Ids(),
            null
        );
        var outcome = Plan([Mutant(0, false)], Walked(Passing(3), coverage), Strict);
        await Assert.That(outcome.Plans.Single().Execution.ToIsolated().Likely).IsNull();
    }

    /// <summary>並列の一括対照では連番 1 から 5 が到達し直列の対照がテストを 2・0・1 の順に走らせてテスト 1 が fixture を共有する基準観測</summary>
    private static BaselineProfile ReorderedWalk()
    {
        var batch = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>(),
            Ids(1, 2, 3, 4, 5),
            null
        );
        var serial = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>
            {
                [new MutantId(1)] = Order(0, 2),
                [new MutantId(2)] = Order(1),
                [new MutantId(3)] = Order(1),
            },
            Ids(5),
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(5)] = Order(0) }
        );
        var profile = Profile(Passing(3), batch);
        return profile with
        {
            Walk = new WalkBasis(
                [
                    [new(2)],
                    [new(0)],
                    [new(1)],
                ],
                serial,
                profile.Roster,
                profile.Tests,
                new HashSet<TestIndex> { new(1) }
            ),
        };
    }

    /// <summary>テスト一件ずつの単位で二つの対照の被覆が一致する基準観測</summary>
    private static BaselineProfile Walked(IReadOnlyList<TestCaseInfo> tests, CoverageMap coverage)
    {
        var profile = Profile(tests, coverage);
        return profile with
        {
            Walk = new WalkBasis(
                [.. tests.Select(test => new[] { test.Index })],
                coverage,
                profile.Roster,
                profile.Tests,
                new HashSet<TestIndex>()
            ),
        };
    }

    /// <summary>連番からの変異の集合</summary>
    private static HashSet<MutantId> Ids(params int[] ids) =>
        ids.Select(id => new MutantId(id)).ToHashSet();
}
