using System.Reflection;
using System.Runtime.Loader;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>
/// VSTest adapter での証明付き共有実行の単位の判別
/// 単位の外で状態を共有するテストの判別
/// </summary>
/// <remarks>
/// 一回の executor 呼び出しで直列に走らせる単位
/// NUnit は fixture の instance を class の全テストで共有するので単位は test class
/// MSTest の単位は ClassInitialize か ClassCleanup のある class なら test class (どちらも無ければテスト一件)
/// 並べ替えても class・method の順に続けて走らせて class の短い method を一つの単位に束ねる処理
/// 利用者が fixture の間の順か依存を宣言した範囲をさらに一つの単位にまとめる処理
/// 宣言の範囲 (NUnit の class の Order なら名前空間の suite・MSTest の DependsOn なら依存する class と依存される class)
/// </remarks>
public sealed partial class VstestTestHost
{
    /// <summary>fixture の中か名前空間の suite の中の順を宣言する NUnit の属性の完全名</summary>
    private const string NunitOrder = "NUnit.Framework.OrderAttribute";

    /// <summary>先に走らせるテストを宣言する MSTest の属性の完全名</summary>
    private const string MstestDependsOn =
        "Microsoft.VisualStudio.TestTools.UnitTesting.DependsOnAttribute";

    /// <inheritdoc />
    public WorkerResponse SerialControl(WorkerRequest.SerialControl request)
    {
        if (TestSelection.Problem(request.TestIds, byId.ContainsKey) is { } problem)
        {
            return new WorkerResponse.Failed(problem);
        }

        var classes = request
            .TestIds.Distinct(StringComparer.Ordinal)
            .ToDictionary(
                id => id,
                id => ClassOf(byId[id].FullyQualifiedName),
                StringComparer.Ordinal
            );
        if (Assembly() is not { } assembly || PlatformTestHost.Types(assembly) is not { } types)
        {
            return units.SerialControl(
                request,
                UnitKeys.Fixed(_ => WalkOrder.Whole),
                id => byId[id].DisplayName,
                request.TestIds
            );
        }

        var ordered = OrderScopes(types);
        var lifetimes = new SharedLifetimes(
            types,
            assembly.CustomAttributes,
            DeployedLifetimes.Read(testAssembly)
        );
        var scopes = classes
            .Values.Distinct(StringComparer.Ordinal)
            .ToDictionary(
                name => name,
                name =>
                    (
                        Order: ordered(name).ToArray(),
                        Lifetime: lifetimes
                            .Scopes(assembly.GetType(name.Split('(')[0]), name)
                            .ToArray()
                    ),
                StringComparer.Ordinal
            );
        var keys = UnitKeys.Merged(
            request.TestIds,
            id => scopes[classes[id]].Order.Concat(scopes[classes[id]].Lifetime),
            id => classes[id],
            [id => classes[id], id => MethodOf(byId[id].FullyQualifiedName)]
        );
        return units.SerialControl(
            request,
            keys,
            id => byId[id].DisplayName,
            [.. request.TestIds.Where(id => lifetimes.Outlive(null, classes[id]))]
        );
    }

    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request) => units.Step(request, byId.ContainsKey);

    /// <summary>完全名から取り出す test class の部分(括弧の外の最後の区切りより前)</summary>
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

    /// <summary>完全名からテストケースの引数と型の引数を除いた method の名前</summary>
    private static string MethodOf(string fullyQualifiedName)
    {
        var end = fullyQualifiedName.IndexOfAny(['(', '<'], ClassOf(fullyQualifiedName).Length);
        return end < 0 ? fullyQualifiedName : fullyQualifiedName[..end];
    }

    /// <summary>NUnit と MSTest で利用者が宣言した順を共有する範囲</summary>
    /// <remarks>
    /// NUnit の method の Order の範囲は fixture
    /// 基底か外側の class から受け継いだものも含めた class の Order の範囲は fixture を子に持つ名前空間の suite
    /// NUnit がその suite の子 (fixture と入れ子の名前空間の suite) を並べるので入れ子の名前空間の fixture も範囲内
    /// SetUpFixture は名前空間の suite を置き換えるのでその Order の範囲は一つ上の名前空間
    /// MSTest の DependsOn の範囲は宣言した class
    /// 別の class を指す場合は依存する class と依存される class が一つの範囲
    /// </remarks>
    /// <param name="types">テスト assembly の型</param>
    /// <returns>
    /// test class の名前からその class のテストが属する範囲の名前への対応
    /// 引数付きの fixture で対応を引くときの名前は括弧から後を除いたもの
    /// </returns>
    public static Func<string, IEnumerable<string>> OrderScopes(IReadOnlyCollection<Type> types)
    {
        var spaces = types
            .Where(FixtureOrdered)
            .Select(SuiteOf)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var links = new List<(string Class, string Scope)>();
        foreach (var type in types)
        {
            var dependencies = Dependencies(type).ToArray();
            if (type.FullName is { } name && (dependencies.Length > 0 || MethodsOrdered(type)))
            {
                links.Add((name, name));
                links.AddRange(
                    dependencies
                        .OfType<Type>()
                        .Select(target => target.FullName)
                        .OfType<string>()
                        .SelectMany(target => new[] { (name, target), (target, target) })
                );
            }
        }

        var classes = links.ToLookup(
            link => link.Class,
            link => $"class {link.Scope}",
            StringComparer.Ordinal
        );
        return testClass =>
        {
            var open = testClass.IndexOf('(', StringComparison.Ordinal);
            var bare = open < 0 ? testClass : testClass[..open];
            var space = bare.LastIndexOf('.') is var dot and >= 0 ? bare[..dot] : "";
            return spaces
                .Where(scope =>
                    scope.Length == 0
                    || space == scope
                    || space.StartsWith(scope + ".", StringComparison.Ordinal)
                )
                .Select(scope => $"namespace {scope}")
                .Concat(classes[bare]);
        };
    }

    /// <summary>
    /// NUnit が fixture の間の順を宣言した class かどうかの判定
    /// 基底の class と外側の class からの宣言の継承
    /// </summary>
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

    /// <summary>
    /// NUnit が class を並べる名前空間の suite
    /// SetUpFixture は自らが名前空間の suite なので一つ上
    /// </summary>
    private static string SuiteOf(Type type)
    {
        var space = type.Namespace ?? "";
        if (
            !WalkOrder
                .Attributes(type)
                .Any(attribute => WalkOrder.Is(attribute, SharedLifetimes.SetUpFixture))
        )
        {
            return space;
        }

        var dot = space.LastIndexOf('.');
        return dot < 0 ? "" : space[..dot];
    }

    /// <summary>NUnit が fixture の中の順を宣言した method を持つ class か</summary>
    private static bool MethodsOrdered(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Any(method =>
                method.CustomAttributes.Any(attribute => WalkOrder.Is(attribute, NunitOrder))
            );

    /// <summary>MSTest の DependsOn を class か method に宣言した class について宣言ごとに得る構築子の引数の値(別の class を指すものは型)</summary>
    private static IEnumerable<object?> Dependencies(Type type) =>
        type
            .CustomAttributes.Concat(
                type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                    .SelectMany(method => method.CustomAttributes)
            )
            .Where(attribute => WalkOrder.Is(attribute, MstestDependsOn))
            .SelectMany(attribute =>
                attribute.ConstructorArguments.Select(argument => argument.Value).DefaultIfEmpty()
            );

    /// <summary>
    /// 単位のテストを一回の executor 呼び出しで走らせた観測
    /// adapter が途中で止めないため最初の失敗でも打ち切りなし
    /// </summary>
    private RunObservation Unit(IReadOnlyList<string> ids, Action? starting)
    {
        var observation = new RunObservation(ids) { Starting = starting };
        Execute(Cases(ids), new VstestRunRecorder(accessor, observation));
        return observation;
    }

    /// <summary>テスト assembly(読み込めなければ不在)</summary>
    private Assembly? Assembly()
    {
        try
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(testAssembly);
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException)
        {
            return null;
        }
    }
}
