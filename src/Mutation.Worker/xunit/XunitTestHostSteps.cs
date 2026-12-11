using Mutation.Protocol;
using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>証明付き共有実行の一件ずつの実行と、そのための実行順の記録</summary>
public sealed partial class XunitTestHost
{
    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request) =>
        original
            ? new WorkerResponse.Failed("a host opened on the original assembly does not run units with state observation")
            : units.Step(request, byId.ContainsKey);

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

    /// <summary>class か collection の fixture をほかのテストと共有するテスト</summary>
    /// <remarks>一件ずつの実行では fixture を毎回作り直すので、元の一括実行と fixture の状態が揃わない</remarks>
    private string[] SharedFixture(IEnumerable<string> testIds) =>
        testIds.Where(id => Fixtured(byId[id].TestMethod.TestClass)).ToArray();

    /// <summary>class fixture か collection fixture を持つ test class か</summary>
    private static bool Fixtured(ITestClass testClass) =>
        Declares(testClass.Class, "Xunit.IClassFixture`1")
        || testClass.TestCollection.CollectionDefinition is { } definition && Declares(definition, "Xunit.ICollectionFixture`1");

    /// <summary>型が指定の generic interface を実装するか</summary>
    private static bool Declares(ITypeInfo type, string interfaceName) =>
        type.Interfaces.Any(candidate => candidate.Name.StartsWith(interfaceName, StringComparison.Ordinal));

    /// <summary>直列の実行でテストを始めた順を記録して、通知を先へ渡す受け口</summary>
    private sealed class OrderSink(IMessageSink target) : IMessageSink
    {
        /// <summary>始めた順の一意識別子</summary>
        public List<string> Order { get; } = [];

        /// <inheritdoc />
        public bool OnMessage(IMessageSinkMessage message)
        {
            if (message is ITestStarting starting)
            {
                Order.Add(starting.TestCase.UniqueID);
            }

            return target.OnMessage(message);
        }
    }
}
