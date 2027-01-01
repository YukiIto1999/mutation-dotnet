using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>順をたどる走行の進み具合の見積もりの検査</summary>
public sealed class WalkMeterFacts
{
    /// <summary>
    /// 位置を通る変異の数で重み付けし進んだときだけ伝えること
    /// たどり直しで戻らないこと
    /// </summary>
    [Test]
    public async Task Progress_weighs_each_position_by_its_mutants_and_never_goes_back()
    {
        List<int> reported = [];
        var advanced = Meter(reported).Add([Certified(1, 0), Certified(2, 0), Certified(3, 0, 1)]);

        // 仕事は位置 0 が 4・位置 1 が 2・位置 2 が 1 の計 7
        advanced(0, 0);
        advanced(0, 1);
        advanced(0, 0);
        advanced(0, 2);
        advanced(1, 0);
        advanced(2, 0);

        await Assert
            .That(reported)
            .IsEquivalentTo([14, 28, 57, 85], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>複数の worker では全ての受け持ちの和に対する割合を伝えること</summary>
    [Test]
    public async Task Progress_of_parallel_walkers_is_the_share_of_their_total_work()
    {
        List<int> reported = [];
        var meter = Meter(reported);
        var first = meter.Add([Certified(1, 0)]);
        var second = meter.Add([Certified(2, 2)]);

        // それぞれの仕事は 4 で計 8
        first(1, 0);
        second(2, 0);
        first(2, 0);

        await Assert
            .That(reported)
            .IsEquivalentTo([25, 50, 62], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>全ての変異の扱いが決まって途中の位置でたどるのを終えれば残りの仕事も終えたとみなすこと</summary>
    [Test]
    public async Task A_walk_that_ends_early_reports_its_whole_work()
    {
        List<int> reported = [];
        var advanced = Meter(reported).Add([Certified(1, 0, 2)]);

        advanced(0, 1);
        advanced(3, 0);

        await Assert
            .That(reported)
            .IsEquivalentTo([20, 100], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>三件のテストを一件ずつたどる見積もり</summary>
    private static WalkMeter Meter(List<int> reported) =>
        new(Walk(0, 1, 2), progress => reported.Add(((RunProgress.WalkAdvanced)progress).Percent));
}
