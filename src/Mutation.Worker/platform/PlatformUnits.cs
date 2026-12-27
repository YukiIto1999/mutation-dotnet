using System.Collections.ObjectModel;
using System.Reflection;
using Mutation.Platform;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform での証明付き共有実行の単位と、単位の外で状態を共有するテストの判別</summary>
/// <remarks>
/// 単位は、fixture か hook を共有する test class か collection、共有するものが無ければテスト一件で、一つの単位を一つの session で走らせる。session の中を直列にできる基盤では、test class の短いテストを一つの単位に束ねる
/// 利用者が順を宣言した範囲 (TUnit の Order を指定した NotInParallel と ParallelGroup、xUnit の orderer、NUnit の Order、MSTest の DependsOn) は、さらに一つの単位にまとめる
/// </remarks>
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

    /// <inheritdoc />
    public WorkerResponse SerialControl(WorkerRequest.SerialControl request)
    {
        var byId = Index().ById;
        if (Refusal(request.TestIds, byId) is { } refusal)
        {
            return refusal;
        }

        var (keys, shared) = Units(request.TestIds, byId);
        return units.SerialControl(request, keys, id => byId[id].DisplayName, shared);
    }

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

    /// <summary>テストの属する単位と、単位の外で状態を共有するテスト</summary>
    /// <remarks>
    /// テスト assembly を調べられないか、順の宣言がある assembly で test class を引けないテストがあれば、全テストを一つの単位にする。
    /// 調べられないテストは単位の外を共有するとみなす
    /// </remarks>
    private (UnitKeys Keys, IReadOnlyList<string> Shared) Units(
        IReadOnlyList<string> ids,
        Dictionary<string, DiscoveredTest> byId
    )
    {
        var assembly = entryPoint.Module.Assembly;
        if (Types(assembly) is not { } types)
        {
            return (UnitKeys.Fixed(_ => WalkOrder.Whole), ids);
        }

        var attributes = assembly.CustomAttributes.ToArray();
        var definitions = SharedLifetimes.Definitions(types);
        var fixtures = VstestTestHost.OrderScopes(types);
        var lifetimes = new SharedLifetimes(
            types,
            attributes,
            DeployedLifetimes.Read(testAssembly)
        );
        var classes = ids.Select(id => ClassOf(byId[id]))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(
                name => name,
                name =>
                {
                    var type = assembly.GetType(name);
                    return (
                        Type: type,
                        Order: type is null ? [] : Ordered(type).ToArray(),
                        Lifetime: lifetimes.Scopes(type, name).ToArray(),
                        Shared: type is null || lifetimes.Outlive(type, name)
                    );
                },
                StringComparer.Ordinal
            );
        var resolved = ids.Distinct(StringComparer.Ordinal)
            .ToDictionary(
                id => id,
                id => ClassOf(byId[id]) is { } name ? classes[name] : (null, [], [], true),
                StringComparer.Ordinal
            );
        var lanes = TUnitOrderScopes(
            resolved
                .Where(test => test.Value.Type is not null)
                .ToDictionary(
                    test => test.Key,
                    test => Attributes(test.Value.Type!, byId[test.Key].Method, attributes),
                    StringComparer.Ordinal
                )
        );
        string[] shared = [.. ids.Where(id => resolved[id].Shared)];
        if (
            resolved.Values.Any(test => test.Type is null)
            && (lanes.Count > 0 || types.Any(type => Ordered(type).Any()))
        )
        {
            return (UnitKeys.Fixed(_ => WalkOrder.Whole), shared);
        }

        // session の中を直列にできる TUnit はテストを並列に走らせ、どの順でも起こる。ほかの基盤は session の中の並列を止められないので束ねない
        return (
            serialArguments is null
                ? UnitKeys.Merged(
                    ids,
                    Scopes,
                    id => id,
                    [Collection, Class, id => $"{Class(id)}.{byId[id].Method}"]
                )
                : UnitKeys.Merged(ids, Scopes, Class, []),
            shared
        );

        string Class(string id) => ClassOf(byId[id]) ?? id;
        string Collection(string id) =>
            resolved[id].Type is { } type ? lifetimes.Collection(type) ?? Class(id) : id;
        IEnumerable<string> Ordered(Type type) =>
            XunitTestHost
                .OrderScopes(type, definitions, attributes)
                .Concat(fixtures(type.FullName ?? ""));
        IEnumerable<string> Scopes(string id) =>
            [.. resolved[id].Order, .. lanes[id], .. resolved[id].Lifetime];
    }

    /// <summary>位置の class 名からの test class の完全名</summary>
    /// <remarks>TUnit は constructor の引数を取る class の名前に <c>(引数)</c> を付ける。引数の違う class も同じ型の fixture と hook を共有するので、引数を除いて一つの class とみなす</remarks>
    private static string? ClassOf(DiscoveredTest test) => test.Type?.Split('(')[0];

    /// <summary>テストの method (名前が不在なら class の全 method)、class とその基底、assembly の属性</summary>
    private static CustomAttributeData[] Attributes(
        Type type,
        string? method,
        CustomAttributeData[] assembly
    ) =>
        [
            .. type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Where(candidate => method is null || candidate.Name == method)
                .SelectMany(candidate => candidate.CustomAttributes),
            .. WalkOrder.Attributes(type),
            .. assembly,
        ];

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

    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request) =>
        stuck is not null
            ? new WorkerResponse.Failed(stuck)
            : units.Step(request, Index().ById.ContainsKey);

    /// <summary>単位のテストを一つの session で今の活性化のまま走らせた観測</summary>
    private RunObservation Unit(IReadOnlyList<string> ids, bool failFast, Action? starting)
    {
        var byId = Index().ById;
        var run = Session(
            ids.Select(id => byId[id]).ToArray(),
            failFast,
            arguments: serialArguments ?? commonArguments
        );
        var tripped = accessor.TakeHitLimitTripped();
        var observation = new RunObservation(ids) { Starting = starting };
        foreach (var fault in run.Faults)
        {
            observation.Fault(fault);
        }

        foreach (var platformEvent in run.Events)
        {
            Observe(observation, platformEvent, tripped);
        }

        return observation;
    }

    /// <summary>
    /// どのテストにも当たらない UID だけを選ぶ session。TUnit が初回の session で行う console の差し替えや trace の listener の追加を、
    /// 最初の状態の採取より前に済ませる
    /// </summary>
    /// <remarks>どの class にも当たらない UID を一つ選ぶので、どの test class の発見も data source の列挙もしない</remarks>
    /// <returns>テストを一件も走らせず、異常なく終わったか</returns>
    private bool Prime()
    {
        var run = Session(
            [new DiscoveredTest("mutation-dotnet/prime/no-test", "mutation-dotnet prime")],
            false,
            arguments: serialArguments ?? commonArguments
        );
        return run is { Stuck: false, Faults.Count: 0, Events.Count: 0 };
    }

    /// <summary>server mode の実行状態一件の観測への記録</summary>
    /// <remarks>timed-out はテスト単位の時間予算の超過なので probe 上限超過と同じ扱いにする。canceled は結果を得られなかったものとして開始だけを残す</remarks>
    private static void Observe(
        RunObservation observation,
        PlatformEvent platformEvent,
        bool tripped
    )
    {
        var uid = platformEvent.Uid;
        if (platformEvent.IsFailure)
        {
            observation.Fail(
                uid,
                platformEvent.DisplayName,
                platformEvent.State == "timed-out"
                    || tripped
                    || platformEvent.Detail.Contains(
                        InjectionContract.HitLimitMarker,
                        StringComparison.Ordinal
                    )
            );
            return;
        }

        switch (platformEvent.State)
        {
            case "passed":
                observation.Pass(uid);
                break;
            case "skipped":
                observation.Skip(uid);
                break;
            default:
                observation.Start(uid);
                break;
        }
    }

    /// <summary>テスト assembly の型。一部でも読み込めなければ不在</summary>
    /// <param name="assembly">テスト assembly</param>
    /// <returns>入れ子と非公開を含む全ての型</returns>
    internal static Type[]? Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException)
        {
            return null;
        }
    }
}
