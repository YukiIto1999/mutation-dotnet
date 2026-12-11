using System.Reflection;
using System.Runtime.Loader;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>VSTest adapter での証明付き共有実行の単位と、単位の外で状態を共有するテストの判別</summary>
/// <remarks>
/// 単位は test class で、一回の executor 呼び出しで class のテストを直列に走らせる。NUnit の fixture の instance と OneTimeSetUp、MSTest の ClassInitialize の寿命は一括実行と揃う
/// NUnit の SetUpFixture と MSTest の AssemblyInitialize は単位をまたいで一度だけ走るので、その下のテストは単位の外の hook を共有するとみなす
/// </remarks>
public sealed partial class VstestTestHost
{
    /// <summary>namespace の初期化を宣言する NUnit の属性の型名</summary>
    private const string SetUpFixture = "SetUpFixtureAttribute";

    /// <summary>assembly の初期化と後始末を宣言する MSTest の属性の型名</summary>
    private static readonly string[] AssemblyHooks = ["AssemblyInitializeAttribute", "AssemblyCleanupAttribute"];

    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request) =>
        original
            ? new WorkerResponse.Failed("a host opened on the original assembly does not run units with state observation")
            : units.Step(request, byId.ContainsKey);

    /// <summary>完全名から test class の部分。括弧の外の最後の区切りより前</summary>
    /// <param name="fullyQualifiedName">adapter が報告した test case の完全名</param>
    /// <returns>引数付きの fixture を含む class の名前</returns>
    internal static string ClassOf(string fullyQualifiedName)
    {
        var depth = 0;
        var last = -1;
        for (var i = 0; i < fullyQualifiedName.Length; i++)
        {
            switch (fullyQualifiedName[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case '.' when depth == 0:
                    last = i;
                    break;
            }
        }

        return last < 0 ? fullyQualifiedName : fullyQualifiedName[..last];
    }

    /// <summary>単位のテストを一回の executor 呼び出しで走らせた観測。adapter は途中で止めないので最初の失敗でも打ち切らない</summary>
    private RunObservation Unit(IReadOnlyList<string> ids, Action? starting)
    {
        var observation = new RunObservation(ids) { Starting = starting };
        Execute(Cases(ids), new VstestRunRecorder(accessor, observation));
        return observation;
    }

    /// <summary>test class ごとの単位。class は名簿での最初の出現の順、class の中は名簿の順</summary>
    private IReadOnlyList<string>[] ClassUnits(IReadOnlyList<string> ids) =>
        ids.GroupBy(id => ClassOf(byId[id].FullyQualifiedName), StringComparer.Ordinal).Select(group => (IReadOnlyList<string>)group.ToArray()).ToArray();

    /// <summary>単位の外の hook を共有するテスト。テスト assembly を調べられなければ全テスト</summary>
    private string[] Shared(IReadOnlyList<string> ids)
    {
        if (Types() is not { } types || types.Any(HasAssemblyHook))
        {
            return [.. ids];
        }

        var scopes = types.Where(type => type.CustomAttributes.Any(a => a.AttributeType.Name == SetUpFixture)).Select(type => type.Namespace ?? "").ToArray();
        return ids.Where(id => scopes.Any(scope => scope.Length == 0 || ClassOf(byId[id].FullyQualifiedName).StartsWith(scope + ".", StringComparison.Ordinal)))
            .ToArray();
    }

    /// <summary>assembly の初期化か後始末を宣言する型か。MSTest はこれらを public static に限る</summary>
    private static bool HasAssemblyHook(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Any(method => method.CustomAttributes.Any(a => AssemblyHooks.Contains(a.AttributeType.Name, StringComparer.Ordinal)));

    /// <summary>テスト assembly の型。一部でも読み込めなければ不在</summary>
    private Type[]? Types()
    {
        try
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(testAssembly).GetTypes();
        }
        catch (Exception exception) when (exception is ReflectionTypeLoadException or IOException or BadImageFormatException)
        {
            return null;
        }
    }
}
