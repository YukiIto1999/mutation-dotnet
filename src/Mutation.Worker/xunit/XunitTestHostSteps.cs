using System.Diagnostics;
using Mutation.Protocol;
using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>証明付き共有実行の一件ずつの実行と、そのための実行順の記録</summary>
public sealed partial class XunitTestHost
{
    /// <inheritdoc />
    public WorkerResponse Step(WorkerRequest.Step request)
    {
        if (original || HostEnvironment.IsPreactivated)
        {
            return new WorkerResponse.Failed("a host opened on the original or a preactivated assembly does not run single tests with state observation");
        }

        if (!byId.TryGetValue(request.TestId, out var testCase))
        {
            return new WorkerResponse.Failed($"the step names an unknown test: {request.TestId}");
        }

        if (request.Observe && !walk.Fresh)
        {
            if (request.MutantId >= 0)
            {
                return new WorkerResponse.Failed("the reference state was not observed before the mutant step");
            }

            walk.Capture();
        }

        var stopwatch = Stopwatch.StartNew();
        accessor.Activate(request.MutantId, request.HitLimit ?? long.MaxValue);
        var observation = new RunObservation([request.TestId]);
        var sink = new MutantRunSink(accessor, observation, failFast: true);
        controller.RunTests([testCase], sink, serialOptions);
        sink.Finished.Wait();
        var reached = accessor.TakeReached();
        accessor.Activate(-1, long.MaxValue);
        var settled = RunOutcomes.Settle(observation, stopwatch.Elapsed.TotalMilliseconds, reached);
        if (settled is not WorkerResponse.RunCompleted completed)
        {
            walk.Invalidate();
            return settled;
        }

        return new WorkerResponse.Stepped(completed.Outcome, completed.Ms, completed.Reached, completed.FailedTestIds ?? [], Observe(request));
    }

    /// <summary>照合の指定に従う基準の更新と、基準からの変化</summary>
    private IReadOnlyList<string> Observe(WorkerRequest.Step request)
    {
        if (!request.Observe)
        {
            walk.Invalidate();
            return [];
        }

        return request.MutantId < 0 ? walk.Advance() : walk.Compare();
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
