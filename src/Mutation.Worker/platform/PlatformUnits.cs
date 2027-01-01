using System.Reflection;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform での証明付き共有実行の単位と単位の外で状態を共有するテストの判別</summary>
/// <remarks>
/// 単位は fixture か hook を共有する test class か collection(共有するものが無ければテスト一件)
/// 一つの単位を一つの session で走らせる方式
/// session の中を直列にできる基盤では test class の短いテストを一つの単位に束ねる方式
/// 利用者が順を宣言した範囲はさらに一つの単位にまとめる対象
/// 利用者による順の宣言 (TUnit の Order を指定した NotInParallel と ParallelGroup・xUnit の orderer・NUnit の Order・MSTest の DependsOn)
/// </remarks>
public sealed partial class PlatformTestHost
{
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

    /// <summary>テストの属する単位と単位の外で状態を共有するテスト</summary>
    /// <remarks>
    /// テスト assembly を調べられない場合か順の宣言がある assembly で test class を引けないテストがある場合は全テストを一つの単位にする扱い
    /// 調べられないテストは単位の外を共有するとみなす扱い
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
        var resolved = Resolve(ids, byId, assembly, lifetimes, Ordered);
        var lanes = TUnitOrderScopes(Declarations(resolved, byId, attributes));
        string[] shared = [.. ids.Where(id => resolved[id].Shared)];
        if (
            resolved.Values.Any(test => test.Type is null)
            && (lanes.Count > 0 || types.Any(type => Ordered(type).Any()))
        )
        {
            return (UnitKeys.Fixed(_ => WalkOrder.Whole), shared);
        }

        // session の中を直列にできる TUnit でのテストの並列走行(どの順でも起こる可能性)
        // ほかの基盤は session の中の並列を止められないのでテストを束ねない扱い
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

    /// <summary>
    /// test class を一度ずつ引いて得た一意識別子ごとの class の素性
    /// class を引けないテストは型が不在で単位の外を共有
    /// </summary>
    /// <param name="ids">単位に分けるテストの一意識別子</param>
    /// <param name="byId">一意識別子から発見したテストへの対応</param>
    /// <param name="assembly">テスト assembly</param>
    /// <param name="lifetimes">テスト assembly の共有する寿命の判別</param>
    /// <param name="ordered">利用者が順を宣言した範囲のうち型が属する範囲</param>
    private static Dictionary<string, ResolvedClass> Resolve(
        IReadOnlyList<string> ids,
        Dictionary<string, DiscoveredTest> byId,
        Assembly assembly,
        SharedLifetimes lifetimes,
        Func<Type, IEnumerable<string>> ordered
    )
    {
        var classes = ids.Select(id => ClassOf(byId[id]))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(
                name => name,
                name =>
                {
                    var type = assembly.GetType(name);
                    return new ResolvedClass(
                        type,
                        type is null ? [] : ordered(type).ToArray(),
                        lifetimes.Scopes(type, name).ToArray(),
                        type is null || lifetimes.Outlive(type, name)
                    );
                },
                StringComparer.Ordinal
            );
        return ids.Distinct(StringComparer.Ordinal)
            .ToDictionary(
                id => id,
                id =>
                    ClassOf(byId[id]) is { } name
                        ? classes[name]
                        : new ResolvedClass(null, [], [], true),
                StringComparer.Ordinal
            );
    }

    /// <summary>test class を引けたテストごとの属性(TUnit の順の宣言の探索用)</summary>
    private static Dictionary<string, CustomAttributeData[]> Declarations(
        Dictionary<string, ResolvedClass> resolved,
        Dictionary<string, DiscoveredTest> byId,
        CustomAttributeData[] attributes
    ) =>
        resolved
            .Where(test => test.Value.Type is not null)
            .ToDictionary(
                test => test.Key,
                test => Attributes(test.Value.Type!, byId[test.Key].Method, attributes),
                StringComparer.Ordinal
            );

    /// <summary>位置の class 名からの test class の完全名</summary>
    /// <remarks>
    /// TUnit は constructor の引数を取る class の名前に <c>(引数)</c> を付ける方式
    /// 引数の違う class も同じ型の fixture と hook を共有するので引数を除いて一つの class とみなす扱い
    /// </remarks>
    private static string? ClassOf(DiscoveredTest test) => test.Type?.Split('(')[0];

    /// <summary>テストの method (名前が不在なら class の全 method)・class とその基底・assembly の属性</summary>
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
    /// どのテストにも当たらない UID だけを選ぶ session
    /// TUnit が初回の session で行う console の差し替えや trace の listener の追加を最初の状態の採取より前に済ませる処理
    /// </summary>
    /// <remarks>どの class にも当たらない UID を一つ選ぶのでどの test class の発見も data source の列挙もしない処理</remarks>
    /// <returns>テストを一件も走らせず異常なく終わったかを示す真偽値</returns>
    private bool Prime()
    {
        var run = Session(
            [new DiscoveredTest("mutation-dotnet/prime/no-test", "mutation-dotnet prime")],
            false,
            arguments: serialArguments ?? commonArguments
        );
        return run is { Stuck: false, Faults.Count: 0, Events.Count: 0 };
    }

    /// <summary>テスト assembly の型(一部でも読み込めなければ不在)</summary>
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

    /// <summary>テストの test class の型・その型が属する順と寿命の範囲・単位の外で状態を共有するかどうかをまとめた情報</summary>
    /// <param name="Type">test class の型(引けなければ不在)</param>
    /// <param name="Order">利用者が順を宣言した範囲</param>
    /// <param name="Lifetime">fixture や hook を共有する寿命の範囲</param>
    /// <param name="Shared">単位の外で状態を共有するか</param>
    private readonly record struct ResolvedClass(
        Type? Type,
        string[] Order,
        string[] Lifetime,
        bool Shared
    );
}
