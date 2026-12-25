using Mutation.Protocol;
using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>証明付き共有実行の単位ごとの実行</summary>
/// <remarks>
/// 単位は collection fixture を持つ collection、class fixture を持つ test class、どちらも無ければテスト一件である
/// fixture を使うテストを一つの実行要求で走らせるので、fixture の寿命は元の一括実行と揃う
/// </remarks>
public sealed partial class XunitTestHost
{
    /// <inheritdoc />
    public WorkerResponse SerialControl(WorkerRequest.SerialControl request) =>
        TestSelection.Problem(request.TestIds, byId.ContainsKey) is { } problem
            ? new WorkerResponse.Failed(problem)
            : units.SerialControl(request, id => Unit(byId[id]), id => byId[id].DisplayName, []);

    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request) => units.Step(request, byId.ContainsKey);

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

    /// <summary>テストの属する単位の名前</summary>
    private static string Unit(ITestCase testCase)
    {
        var testClass = testCase.TestMethod.TestClass;
        if (testClass.TestCollection.CollectionDefinition is { } definition && Declares(definition, "Xunit.ICollectionFixture`1"))
        {
            return $"collection {testClass.TestCollection.UniqueID}";
        }

        return Declares(testClass.Class, "Xunit.IClassFixture`1")
            || testClass.TestCollection.CollectionDefinition is { } shared && Declares(shared, "Xunit.IClassFixture`1")
                ? $"class {testClass.Class.Name}"
                : $"test {testCase.UniqueID}";
    }

    /// <summary>型が指定の generic interface を実装するか</summary>
    private static bool Declares(ITypeInfo type, string interfaceName) =>
        type.Interfaces.Any(candidate => candidate.Name.StartsWith(interfaceName, StringComparison.Ordinal));
}
