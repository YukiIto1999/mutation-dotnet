using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class MutantSchedulerFacts
{
    /// <summary>直列の対照があれば、到達した変異を対照の順に並べた被覆テストの証明付き計画にし、証明できない変異を新規 process に回すこと</summary>
    /// <remarks>
    /// 連番 0 はどちらの対照でも不到達、1 はテスト 0 と 2 が被覆、2 は source 上の static 文脈、3 は fixture を共有するテストだけが被覆、
    /// 4 は並列の一括対照でだけ到達、5 は static 初期化を引き起こしたテストを持つ
    /// </remarks>
    [Test]
    public async Task Strict_with_a_walk_certifies_covered_mutants_and_isolates_the_unprovable()
    {
        var mutants = new[] { Mutant(0, false), Mutant(1, false), Mutant(2, true), Mutant(3, false), Mutant(4, false), Mutant(5, false) };
        var batch = new CoverageMap(new Dictionary<MutantId, IReadOnlyList<TestIndex>>(), Ids(1, 2, 3, 4, 5), null);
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
        profile = profile with { Walk = new WalkBasis([[new(2)], [new(0)], [new(1)]], serial, profile.Roster, profile.Tests, new HashSet<TestIndex> { new(1) }) };

        var outcome = Plan(mutants, profile, Strict);

        await Assert.That(outcome.NoCoverageMutants.Select(id => id.Value).ToArray()).IsEquivalentTo([0]);
        var certified = outcome.Plans.Single(plan => plan.Execution is MutantExecution.Certified);
        await Assert.That(certified.MutantId.Value).IsEqualTo(1);
        await Assert.That(((MutantExecution.Certified)certified.Execution).Observers.SequenceEqual(Order(2, 0))).IsTrue();
        await Assert.That(outcome.Plans.Where(plan => plan.Execution is MutantExecution.Isolated).Select(plan => plan.MutantId.Value).ToArray())
            .IsEquivalentTo([2, 3, 4, 5]);
        var matrix = Plan(mutants, profile, Strict with { DetectionMatrix = true });
        await Assert.That(matrix.Plans.All(plan => plan.Execution is MutantExecution.Isolated)).IsTrue();
    }

    /// <summary>連番からの変異の集合</summary>
    private static HashSet<MutantId> Ids(params int[] ids) => ids.Select(id => new MutantId(id)).ToHashSet();
}
