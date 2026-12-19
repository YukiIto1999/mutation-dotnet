using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Mutation.Protocol;
using Mutation.Platform;

namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform での証明付き共有実行の単位と、単位の外で状態を共有するテストの判別</summary>
/// <remarks>
/// 単位は session の中を直列にできる基盤では test class、ほかではテスト一件で、一つの単位を一つの session で走らせる
/// TUnit の共有する data source と、assembly か test session の範囲の hook は単位をまたいで状態を持つので、その下のテストは単位の外を共有するとみなす
/// </remarks>
public sealed partial class PlatformTestHost
{
    /// <summary>TUnit の hook を宣言する属性の型名</summary>
    private static readonly string[] HookAttributes = ["BeforeAttribute", "AfterAttribute", "BeforeEveryAttribute", "AfterEveryAttribute"];

    /// <summary>単位をまたいで一度だけ走る hook の範囲の名前</summary>
    private static readonly string[] WideHooks = ["Assembly", "TestSession", "TestDiscovery"];

    /// <summary>型の宣言を調べる範囲</summary>
    [SuppressMessage("Major Vulnerability", "S3011:Reflection should not be used to increase accessibility",
        Justification = "非公開の hook や data source の宣言の属性を読むだけで、member を呼ばない")]
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request)
    {
        if (original)
        {
            return new WorkerResponse.Failed("a host opened on the original assembly does not run units with state observation");
        }

        return stuck is not null ? new WorkerResponse.Failed(stuck) : units.Step(request, Index().ById.ContainsKey);
    }

    /// <summary>単位のテストを一つの session で今の活性化のまま走らせた観測</summary>
    private RunObservation Unit(IReadOnlyList<string> ids, bool failFast, Action? starting)
    {
        var byId = Index().ById;
        var run = Session(ids.Select(id => byId[id]).ToArray(), failFast, arguments: serialArguments ?? commonArguments);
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
        var run = Session([new DiscoveredTest("mutation-dotnet/prime/no-test", "mutation-dotnet prime")], false, arguments: serialArguments ?? commonArguments);
        return run is { Stuck: false, Faults.Count: 0, Events.Count: 0 };
    }

    /// <summary>server mode の実行状態一件の観測への記録</summary>
    /// <remarks>timed-out はテスト単位の時間予算の超過なので probe 上限超過と同じ扱いにする。canceled は結果を得られなかったものとして開始だけを残す</remarks>
    private static void Observe(RunObservation observation, PlatformEvent platformEvent, bool tripped)
    {
        var uid = platformEvent.Uid;
        if (platformEvent.IsFailure)
        {
            observation.Fail(
                uid,
                platformEvent.DisplayName,
                platformEvent.State == "timed-out"
                    || tripped
                    || platformEvent.Detail.Contains(InjectionContract.HitLimitMarker, StringComparison.Ordinal)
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

    /// <summary>証明付き共有実行の単位。直列にできる基盤では class ごと、ほかではテスト一件ずつ。並びは名簿の最初の出現の順</summary>
    private IReadOnlyList<string>[] WalkUnits(IReadOnlyList<string> ids, Dictionary<string, DiscoveredTest> byId) =>
        serialArguments is null
            ? ids.Select(id => (IReadOnlyList<string>)[id]).ToArray()
            : ids.GroupBy(id => byId[id].Type ?? id, StringComparer.Ordinal).Select(group => (IReadOnlyList<string>)group.ToArray()).ToArray();

    /// <summary>単位の外で状態を共有するテスト。テスト assembly を調べられなければ全テスト</summary>
    private string[] Shared(IReadOnlyList<string> ids, Dictionary<string, DiscoveredTest> byId)
    {
        var assembly = entryPoint.Module.Assembly;
        if (Types(assembly) is not { } types || types.Any(type => type.GetMethods(Declared).Any(WideHook)))
        {
            return [.. ids];
        }

        var verdicts = ids.Select(id => byId[id].Type).OfType<string>().Distinct(StringComparer.Ordinal)
            .ToDictionary(name => name, name => SharesState(assembly.GetType(name)), StringComparer.Ordinal);
        return ids.Where(id => byId[id].Type is not { } name || verdicts[name]).ToArray();
    }

    /// <summary>単位をまたぐ data source か依存関係を宣言する class か。型を解決できなければ真</summary>
    private static bool SharesState(Type? type) =>
        type is null
        || Declarations(type).Any(attributes => attributes.Any(attribute =>
            attribute.AttributeType.Name == "DependsOnAttribute" || SharedSource(attribute)));

    /// <summary>class と、その constructor の引数、property、method とその引数の属性</summary>
    private static IEnumerable<IEnumerable<CustomAttributeData>> Declarations(Type type)
    {
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            yield return current.CustomAttributes;
            foreach (var member in current.GetMembers(Declared))
            {
                yield return member.CustomAttributes;
            }

            foreach (var method in current.GetConstructors(Declared).Cast<MethodBase>().Concat(current.GetMethods(Declared)))
            {
                foreach (var parameter in method.GetParameters())
                {
                    yield return parameter.CustomAttributes;
                }
            }
        }
    }

    /// <summary>None 以外の共有を指定した ClassDataSource か</summary>
    private static bool SharedSource(CustomAttributeData attribute) =>
        attribute.AttributeType.Name.StartsWith("ClassDataSourceAttribute", StringComparison.Ordinal)
        && attribute.NamedArguments.Any(argument => argument.MemberName == "Shared" && Names(argument.TypedValue).Any(name => name != "None"));

    /// <summary>assembly か test session の範囲の hook か</summary>
    private static bool WideHook(MethodInfo method) =>
        method.CustomAttributes.Any(attribute => HookAttributes.Contains(attribute.AttributeType.Name, StringComparer.Ordinal)
            && attribute.ConstructorArguments.Any(argument => Names(argument).Any(name => WideHooks.Contains(name, StringComparer.Ordinal))));

    /// <summary>enum の値か enum の配列の値の名前</summary>
    private static IEnumerable<string> Names(CustomAttributeTypedArgument argument) =>
        argument.Value switch
        {
            ReadOnlyCollection<CustomAttributeTypedArgument> items => items.SelectMany(Names),
            { } value when argument.ArgumentType.IsEnum => [Enum.GetName(argument.ArgumentType, value) ?? value.ToString() ?? ""],
            _ => [],
        };

    /// <summary>テスト assembly の型。一部でも読み込めなければ不在</summary>
    private static Type[]? Types(Assembly assembly)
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
