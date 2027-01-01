extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;
using static Mutation.Tests.DeclaredOrderFacts;

namespace Mutation.Tests;

/// <summary>TUnit の NotInParallel と ParallelGroup の Order が共有する順を一つの単位にまとめる検査</summary>
public sealed class DeclaredOrderTUnitFacts
{
    /// <summary>TUnit の NotInParallel で Order を指定した列では列の全テストを class をまたいで一つの単位にし Order の無い列では単位を変えないこと</summary>
    [Test]
    public async Task TUnit_ordered_not_in_parallel_joins_the_lane()
    {
        var units = TUnitUnits(
            typeof(LaneFirst),
            typeof(CalmFirst),
            typeof(LaneSecond),
            typeof(CalmSecond),
            typeof(LaneUnordered),
            typeof(GlobalUnordered)
        );

        await Assert
            .That(units)
            .IsEqualTo("LaneFirst,LaneSecond,LaneUnordered CalmFirst CalmSecond GlobalUnordered");
    }

    /// <summary>NotInParallel から派生した属性は構築子で key と Order を決めうるので Order の無い列を含む全ての NotInParallel のテストと一つの単位にすること</summary>
    [Test]
    public async Task TUnit_derived_not_in_parallel_joins_every_not_in_parallel_test()
    {
        await Assert
            .That(TUnitUnits(typeof(DerivedFirst), typeof(DerivedSecond)))
            .IsEqualTo("DerivedFirst,DerivedSecond");
        await Assert
            .That(
                TUnitUnits(
                    typeof(CalmFirst),
                    typeof(GroupLate),
                    typeof(DerivedFirst),
                    typeof(GlobalUnordered)
                )
            )
            .IsEqualTo("CalmFirst,DerivedFirst,GlobalUnordered GroupLate");
    }

    /// <summary>ParallelGroup に Order を指定した group があれば group に属する全テストを一つの単位にすること(無ければ単位の変更なし)</summary>
    [Test]
    public async Task TUnit_ordered_parallel_groups_join_every_grouped_test()
    {
        await Assert
            .That(TUnitUnits(typeof(GroupEarly), typeof(CalmFirst), typeof(GroupLate)))
            .IsEqualTo("GroupEarly,GroupLate CalmFirst");
        await Assert
            .That(TUnitUnits(typeof(GroupLate), typeof(GroupOther)))
            .IsEqualTo("GroupLate GroupOther");
    }

    /// <summary>test class を一意識別子とし TUnit の宣言した順で併合した単位</summary>
    private static string TUnitUnits(params Type[] classes)
    {
        var lanes = PlatformTestHost.TUnitOrderScopes(
            classes.ToDictionary(type => type.Name, type => type.CustomAttributes.ToArray())
        );
        return Units([.. classes.Select(type => type.Name)], id => id, id => lanes[id]);
    }

    /// <summary>Order を指定した列の最初の TUnit の class</summary>
    [NotInParallel("lane", Order = 1)]
    public sealed class LaneFirst;

    /// <summary>Order を指定した列の二番目の TUnit の class</summary>
    [NotInParallel("lane", Order = 2)]
    public sealed class LaneSecond;

    /// <summary>Order を指定した列に Order を指定せずに入る TUnit の class</summary>
    [NotInParallel("lane")]
    public sealed class LaneUnordered;

    /// <summary>Order の無い列の TUnit の class</summary>
    [NotInParallel("calm")]
    public sealed class CalmFirst;

    /// <summary>Order の無い列の別の TUnit の class</summary>
    [NotInParallel("calm")]
    public sealed class CalmSecond;

    /// <summary>key も Order も無い NotInParallel の TUnit の class</summary>
    [NotInParallel]
    public sealed class GlobalUnordered;

    /// <summary>派生した NotInParallel の列の TUnit の class</summary>
    [SerialLane]
    public sealed class DerivedFirst;

    /// <summary>派生した NotInParallel の列の別の TUnit の class</summary>
    [SerialLane]
    public sealed class DerivedSecond;

    /// <summary>Order を指定した group の TUnit の class</summary>
    [ParallelGroup("early", Order = 1)]
    public sealed class GroupEarly;

    /// <summary>Order を指定しない group の TUnit の class</summary>
    [ParallelGroup("late")]
    public sealed class GroupLate;

    /// <summary>Order を指定しない別の group の TUnit の class</summary>
    [ParallelGroup("other")]
    public sealed class GroupOther;

    /// <summary>NotInParallel から派生して構築子で列を決める属性</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Major Code Smell",
        "S3993",
        Justification = "TUnit0028 が、TUnit の属性の使い方を派生で決め直すことを禁じる"
    )]
    public sealed class SerialLaneAttribute() : NotInParallelAttribute("derived");
}
