using System.Collections.ObjectModel;
using System.Reflection;

namespace Mutation.Worker;

public sealed partial class PlatformTestHost
{
    /// <summary>同じ制約の key のテストを直列にし、Order の順に走らせる TUnit の属性の完全名</summary>
    private const string NotInParallel = "TUnit.Core.NotInParallelAttribute";

    /// <summary>NotInParallel の Order を指定しないときの値</summary>
    private const int UnorderedNotInParallel = 1073741823;

    /// <summary>key の無い NotInParallel の列の名前。key のある列はこれに key を続ける</summary>
    private const string NotInParallelLane = "not-in-parallel";

    /// <summary>key を構築子で決める派生した NotInParallel が属しうる、全ての NotInParallel の列を一つにした列の名前</summary>
    private const string AnyNotInParallelLane = NotInParallelLane + " *";

    /// <summary>group を Order の順に走らせる TUnit の属性の完全名</summary>
    private const string ParallelGroup = "TUnit.Core.ParallelGroupAttribute";

    /// <summary>TUnit で利用者が宣言した順を共有する範囲</summary>
    /// <remarks>
    /// NotInParallel は同じ制約の key のテストを一つの列で直列にし、Order を指定すればその順に走らせる。key の無い宣言は key の無い宣言どうしで一つの列になる。
    /// Order を指定したテストのある列は、列の全テストを一つの範囲にする。ParallelGroup は group を Order の順に走らせるので、Order を指定した group があれば group に属する全テストを一つの範囲にする。
    /// 派生した属性は構築子で key と Order を決めうるので、ParallelGroup なら順を指定したものとみなし、NotInParallel なら全ての NotInParallel の列を順を指定した一つの列にする
    /// </remarks>
    /// <param name="declarations">一意識別子ごとの、テストの method、class とその基底、assembly の属性</param>
    /// <returns>一意識別子から、テストの属する範囲の名前への対応</returns>
    public static ILookup<string, string> TUnitOrderScopes(
        IReadOnlyDictionary<string, CustomAttributeData[]> declarations
    )
    {
        var lanes = declarations
            .SelectMany(test =>
                test.Value.SelectMany(Lanes)
                    .Select(lane => (Test: test.Key, lane.Name, lane.Ordered))
            )
            .ToArray();
        if (lanes.Any(lane => lane.Name == AnyNotInParallelLane))
        {
            lanes =
            [
                .. lanes.Select(lane =>
                    lane.Name.StartsWith(NotInParallelLane, StringComparison.Ordinal)
                        ? (lane.Test, AnyNotInParallelLane, true)
                        : lane
                ),
            ];
        }

        var ordered = lanes
            .Where(lane => lane.Ordered)
            .Select(lane => lane.Name)
            .ToHashSet(StringComparer.Ordinal);
        return lanes
            .Where(lane => ordered.Contains(lane.Name))
            .ToLookup(lane => lane.Test, lane => lane.Name, StringComparer.Ordinal);
    }

    /// <summary>属性が宣言する、TUnit が順に走らせうる列と、その属性が順を指定したか</summary>
    private static IEnumerable<(string Name, bool Ordered)> Lanes(CustomAttributeData attribute)
    {
        if (WalkOrder.Is(attribute, NotInParallel))
        {
            var keys = attribute
                .ConstructorArguments.SelectMany(Strings)
                .Select(key => $"{NotInParallelLane} {key}")
                .DefaultIfEmpty(NotInParallelLane);
            return attribute.AttributeType.FullName == NotInParallel
                ? keys.Select(key => (key, Ordered(attribute, UnorderedNotInParallel)))
                : [(AnyNotInParallelLane, true)];
        }

        return WalkOrder.Is(attribute, ParallelGroup)
            ?
            [
                (
                    "parallel-groups",
                    attribute.AttributeType.FullName != ParallelGroup || Ordered(attribute, 0)
                ),
            ]
            : [];
    }

    /// <summary>属性の Order に、指定しないときの値と違う値を指定したか</summary>
    private static bool Ordered(CustomAttributeData attribute, int unset) =>
        attribute.NamedArguments.Any(argument =>
            argument.MemberName == "Order"
            && argument.TypedValue.Value is int order
            && order != unset
        );

    /// <summary>文字列の値か文字列の配列の値</summary>
    private static IEnumerable<string> Strings(CustomAttributeTypedArgument argument) =>
        argument.Value switch
        {
            string text => [text],
            ReadOnlyCollection<CustomAttributeTypedArgument> items => items.SelectMany(Strings),
            _ => [],
        };
}
