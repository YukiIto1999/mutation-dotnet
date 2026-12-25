using System.Reflection;
using System.Runtime.Loader;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>VSTest adapter での証明付き共有実行の単位と、単位の外で状態を共有するテストの判別</summary>
/// <remarks>
/// 単位は test class で、一回の executor 呼び出しで class のテストを直列に走らせる。NUnit の fixture の instance と OneTimeSetUp、MSTest の ClassInitialize の寿命は一括実行と揃う
/// 利用者が fixture の間の順か依存を宣言した範囲 (NUnit の class の Order なら名前空間の suite、MSTest の DependsOn なら依存する class と依存される class) は、さらに一つの単位にまとめる
/// NUnit の SetUpFixture と MSTest の AssemblyInitialize は単位をまたいで一度だけ走るので、その下のテストは単位の外の hook を共有するとみなす
/// </remarks>
public sealed partial class VstestTestHost
{
    /// <summary>namespace の初期化を宣言する NUnit の属性の型名</summary>
    private const string SetUpFixture = "SetUpFixtureAttribute";

    /// <summary>assembly の初期化と後始末を宣言する MSTest の属性の型名</summary>
    private static readonly string[] AssemblyHooks = ["AssemblyInitializeAttribute", "AssemblyCleanupAttribute"];

    /// <summary>fixture の中か名前空間の suite の中の順を宣言する NUnit の属性の完全名</summary>
    private const string NunitOrder = "NUnit.Framework.OrderAttribute";

    /// <summary>名前空間の suite を置き換える NUnit の属性の完全名</summary>
    private const string NunitSetUpFixture = "NUnit.Framework.SetUpFixtureAttribute";

    /// <summary>先に走らせるテストを宣言する MSTest の属性の完全名</summary>
    private const string MstestDependsOn = "Microsoft.VisualStudio.TestTools.UnitTesting.DependsOnAttribute";

    /// <inheritdoc />
    public WorkerResponse SerialControl(WorkerRequest.SerialControl request)
    {
        if (TestSelection.Problem(request.TestIds, byId.ContainsKey) is { } problem)
        {
            return new WorkerResponse.Failed(problem);
        }

        var types = Types();
        var ordered = types is null ? null : OrderScopes(types);
        var key = WalkOrder.Merge(
            request.TestIds,
            id => ClassOf(byId[id].FullyQualifiedName),
            id => ordered is null ? [WalkOrder.Whole] : ordered(ClassOf(byId[id].FullyQualifiedName))
        );
        return units.SerialControl(request, key, id => byId[id].DisplayName, Shared(request.TestIds, types));
    }

    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request) => units.Step(request, byId.ContainsKey);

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

    /// <summary>NUnit と MSTest で利用者が宣言した順を共有する範囲</summary>
    /// <remarks>
    /// NUnit の method の Order は fixture を範囲にする。class の Order は、基底か外側の class から受け継いだものを含め、fixture を子に持つ名前空間の suite を範囲にする。
    /// NUnit はその suite の子 (fixture と入れ子の名前空間の suite) を並べるので、範囲は入れ子の名前空間の fixture を含む。SetUpFixture は名前空間の suite を置き換えるので、その Order は一つ上の名前空間を範囲にする。
    /// MSTest の DependsOn は宣言した class を範囲にし、別の class を指すものは依存する class と依存される class を一つの範囲にする
    /// </remarks>
    /// <param name="types">テスト assembly の型</param>
    /// <returns>test class の名前から、その class のテストの属する範囲の名前への対応。引数付きの fixture の括弧から後は除いて引く</returns>
    public static Func<string, IEnumerable<string>> OrderScopes(IReadOnlyCollection<Type> types)
    {
        var spaces = types.Where(FixtureOrdered).Select(SuiteOf).Distinct(StringComparer.Ordinal).ToArray();
        var links = new List<(string Class, string Scope)>();
        foreach (var type in types)
        {
            var dependencies = Dependencies(type).ToArray();
            if (type.FullName is { } name && (dependencies.Length > 0 || MethodsOrdered(type)))
            {
                links.Add((name, name));
                links.AddRange(dependencies.OfType<Type>().Select(target => target.FullName).OfType<string>().SelectMany(target => new[] { (name, target), (target, target) }));
            }
        }

        var classes = links.ToLookup(link => link.Class, link => $"class {link.Scope}", StringComparer.Ordinal);
        return testClass =>
        {
            var open = testClass.IndexOf('(', StringComparison.Ordinal);
            var bare = open < 0 ? testClass : testClass[..open];
            var space = bare.LastIndexOf('.') is var dot and >= 0 ? bare[..dot] : "";
            return spaces.Where(scope => scope.Length == 0 || space == scope || space.StartsWith(scope + ".", StringComparison.Ordinal))
                .Select(scope => $"namespace {scope}")
                .Concat(classes[bare]);
        };
    }

    /// <summary>NUnit が fixture の間の順を宣言した class か。基底の class と外側の class の宣言を受け継ぐ</summary>
    private static bool FixtureOrdered(Type type)
    {
        for (Type? current = type; current is not null; current = current.DeclaringType)
        {
            if (WalkOrder.Attributes(current).Any(attribute => WalkOrder.Is(attribute, NunitOrder)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>NUnit が class を並べる名前空間の suite。SetUpFixture は自らが名前空間の suite なので一つ上</summary>
    private static string SuiteOf(Type type)
    {
        var space = type.Namespace ?? "";
        if (!WalkOrder.Attributes(type).Any(attribute => WalkOrder.Is(attribute, NunitSetUpFixture)))
        {
            return space;
        }

        var dot = space.LastIndexOf('.');
        return dot < 0 ? "" : space[..dot];
    }

    /// <summary>NUnit が fixture の中の順を宣言した method を持つ class か</summary>
    private static bool MethodsOrdered(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Any(method => method.CustomAttributes.Any(attribute => WalkOrder.Is(attribute, NunitOrder)));

    /// <summary>MSTest の DependsOn を class か method に宣言した class の、宣言ごとの構築子の引数の値。別の class を指すものは型</summary>
    private static IEnumerable<object?> Dependencies(Type type) =>
        type.CustomAttributes
            .Concat(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).SelectMany(method => method.CustomAttributes))
            .Where(attribute => WalkOrder.Is(attribute, MstestDependsOn))
            .SelectMany(attribute => attribute.ConstructorArguments.Select(argument => argument.Value).DefaultIfEmpty());

    /// <summary>単位のテストを一回の executor 呼び出しで走らせた観測。adapter は途中で止めないので最初の失敗でも打ち切らない</summary>
    private RunObservation Unit(IReadOnlyList<string> ids, Action? starting)
    {
        var observation = new RunObservation(ids) { Starting = starting };
        Execute(Cases(ids), new VstestRunRecorder(accessor, observation));
        return observation;
    }

    /// <summary>単位の外の hook を共有するテスト。テスト assembly を調べられなければ全テスト</summary>
    private string[] Shared(IReadOnlyList<string> ids, Type[]? types)
    {
        if (types is null || types.Any(HasAssemblyHook))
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
