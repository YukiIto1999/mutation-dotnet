using System.Reflection;
using Mutation.Protocol;
using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>証明付き共有実行の単位ごとの実行</summary>
/// <remarks>
/// 単位は collection fixture を持つ collection・class fixture を持つ test class・どちらも無ければテスト一件
/// fixture を使うテストを一つの実行要求で走らせるので fixture の寿命は元の一括実行と同じ
/// 並べ替えても collection・test class・method の順に続けて実行
/// test class の短い method は一つの単位に束ねて実行
/// 利用者が順を宣言した範囲 (test class の中の順なら test class・collection の間の順なら全テスト) はさらに一つの単位にまとめて実行
/// </remarks>
public sealed partial class XunitTestHost
{
    /// <summary>collection か test class の間の順を宣言する xUnit の属性の完全名</summary>
    private static readonly string[] WholeOrderers =
    [
        "Xunit.TestCollectionOrdererAttribute",
        "Xunit.TestClassOrdererAttribute",
    ];

    /// <summary>test class の中の順を宣言する xUnit の属性の完全名</summary>
    private static readonly string[] ClassOrderers =
    [
        "Xunit.TestCaseOrdererAttribute",
        "Xunit.TestMethodOrdererAttribute",
    ];

    /// <summary>test class の全テストが共有する fixture を宣言する interface の名前</summary>
    private const string ClassFixture = "Xunit.IClassFixture`1";

    /// <inheritdoc />
    public WorkerResponse SerialControl(WorkerRequest.SerialControl request)
    {
        if (TestSelection.Problem(request.TestIds, byId.ContainsKey) is { } problem)
        {
            return new WorkerResponse.Failed(problem);
        }

        var keys = UnitKeys.Merged(
            request.TestIds,
            id => Ordered(byId[id]).Concat(Shared(byId[id])),
            Class,
            [
                id => byId[id].TestMethod.TestClass.TestCollection.UniqueID.ToString(),
                Class,
                id => $"{Class(id)}.{byId[id].TestMethod.Method.Name}",
            ]
        );
        return units.SerialControl(request, keys, id => byId[id].DisplayName, []);

        string Class(string id) => byId[id].TestMethod.TestClass.Class.Name;
    }

    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request) => units.Step(request, byId.ContainsKey);

    /// <summary>xUnit で利用者が宣言した順を共有する範囲</summary>
    /// <remarks>
    /// collection か test class の間の順は assembly か collection の定義に宣言
    /// 全テストが一つの範囲 (v2 の TestCollectionOrderer・v3 の TestCollectionOrderer と TestClassOrderer)
    /// test class の中の順は基底から継承したものを含む test class・その method・collection の定義・assembly に宣言
    /// 範囲は test class (v2 と v3 の TestCaseOrderer・v3 の TestMethodOrderer)
    /// 既定の順は宣言とはみなさない扱い
    /// </remarks>
    /// <param name="testClass">テストの class</param>
    /// <param name="definitions">test class が属しうる collection の定義の class</param>
    /// <param name="assembly">テスト assembly の属性</param>
    /// <returns>テストの属する範囲の名前(順の宣言が無ければ空)</returns>
    public static IEnumerable<string> OrderScopes(
        Type testClass,
        IEnumerable<Type> definitions,
        IEnumerable<CustomAttributeData> assembly
    )
    {
        var shared = definitions.SelectMany(WalkOrder.Attributes).Concat(assembly).ToArray();
        if (
            shared.Any(attribute =>
                Array.Exists(WholeOrderers, name => WalkOrder.Is(attribute, name))
            )
        )
        {
            return [WalkOrder.Whole];
        }

        var own = WalkOrder
            .Attributes(testClass)
            .Concat(
                testClass
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                    .SelectMany(method => method.CustomAttributes)
            );
        return shared
            .Concat(own)
            .Any(attribute => Array.Exists(ClassOrderers, name => WalkOrder.Is(attribute, name)))
            ? [$"class {testClass.FullName}"]
            : [];
    }

    /// <summary>単位のテストを今の活性化のまま直列に走らせた観測</summary>
    /// <param name="ids">走らせるテストの一意識別子</param>
    /// <param name="failFast">最初の失敗で打ち切るか</param>
    /// <param name="starting">テストの開始ごとの処理</param>
    /// <returns>要求したテストの観測</returns>
    private RunObservation Serial(IReadOnlyList<string> ids, bool failFast, Action? starting)
    {
        var observation = new RunObservation(ids) { Starting = starting };
        var sink = new MutantRunSink(accessor, observation, failFast);
        controller.RunTests(ids.Select(id => byId[id]).ToList(), sink, serialOptions);
        sink.Finished.Wait();
        return observation;
    }

    /// <summary>テストが属して fixture を共有する範囲(共有するものが無ければ空)</summary>
    private static IEnumerable<string> Shared(ITestCase testCase)
    {
        var testClass = testCase.TestMethod.TestClass;
        var definition = testClass.TestCollection.CollectionDefinition;
        if (definition is not null && Declares(definition, "Xunit.ICollectionFixture`1"))
        {
            return [$"collection {testClass.TestCollection.UniqueID}"];
        }

        return
            Declares(testClass.Class, ClassFixture)
            || definition is not null && Declares(definition, ClassFixture)
            ? [$"fixture {testClass.Class.Name}"]
            : [];
    }

    /// <summary>
    /// 利用者が宣言した順の範囲のうちテストが属する範囲
    /// in-process の発見が与える reflection の型を引けなければ全体
    /// </summary>
    private static IEnumerable<string> Ordered(ITestCase testCase)
    {
        var testClass = testCase.TestMethod.TestClass;
        var collection = testClass.TestCollection;
        if (
            testClass.Class is not IReflectionTypeInfo { Type: { } type }
            || collection.TestAssembly.Assembly
                is not IReflectionAssemblyInfo { Assembly: { } assembly }
        )
        {
            return [WalkOrder.Whole];
        }

        return collection.CollectionDefinition switch
        {
            null => OrderScopes(type, [], assembly.CustomAttributes),
            IReflectionTypeInfo { Type: { } definition } => OrderScopes(
                type,
                [definition],
                assembly.CustomAttributes
            ),
            _ => [WalkOrder.Whole],
        };
    }

    /// <summary>型が指定の generic interface を実装するか</summary>
    private static bool Declares(ITypeInfo type, string interfaceName) =>
        type.Interfaces.Any(candidate =>
            candidate.Name.StartsWith(interfaceName, StringComparison.Ordinal)
        );
}
