using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>直列の対照の観測から求める単位ごとの値の検査</summary>
public sealed class WalkBasisFacts
{
    /// <summary>単位の所要時間は名簿の並びでなく走らせた順の位置が指す単位に含まれる全テストの所要時間の和であること</summary>
    [Test]
    public async Task The_cost_of_a_unit_is_the_sum_of_its_tests()
    {
        var walk = WalkScript.Units([2], [0, 1]);
        walk = walk with
        {
            Tests =
            [
                .. walk.Tests.Select((test, at) => test with { BaselineMs = Math.Pow(10, at) }),
            ],
        };

        await Assert
            .That(new[] { walk.CostMs(0), walk.CostMs(1) })
            .IsEquivalentTo([100d, 11d], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }
}
