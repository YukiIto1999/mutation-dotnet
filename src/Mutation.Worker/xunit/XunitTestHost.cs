using System.Diagnostics;
using Mutation.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>xunit v2 のテスト assembly を常駐で繰り返し実行するホスト</summary>
/// <remarks>テストの一意識別子は ITestCase.UniqueID。theory を前もって展開し、データ行ごとに別の識別子にする</remarks>
public sealed class XunitTestHost : ITestHost
{
    /// <summary>xunit v2 の常駐実行の入口</summary>
    private readonly XunitFrontController controller;

    /// <summary>変異 assembly の切替クラスへの操作</summary>
    private readonly SwitchAccessor accessor;

    /// <summary>発見順のテストの一意識別子</summary>
    private readonly IReadOnlyList<string> order;

    /// <summary>一意識別子から test case への対応</summary>
    private readonly Dictionary<string, ITestCase> byId;

    /// <summary>並列無効を固定した実行設定</summary>
    private readonly ITestFrameworkExecutionOptions executionOptions;

    private XunitTestHost(
        XunitFrontController controller,
        SwitchAccessor accessor,
        IReadOnlyList<string> order,
        Dictionary<string, ITestCase> byId,
        ITestFrameworkExecutionOptions executionOptions
    )
    {
        this.controller = controller;
        this.accessor = accessor;
        this.order = order;
        this.byId = byId;
        this.executionOptions = executionOptions;
    }

    /// <summary>assembly の読込先の差し替えとテスト発見によるホストの開設</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="mutatedDirectory">変異 assembly の置き場</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="original">切替コードのない元の assembly を使う対照か</param>
    /// <returns>実行準備の整ったホスト</returns>
    public static XunitTestHost Open(string testAssembly, string mutatedDirectory, string targetAssemblyName, bool original)
    {
        var mutatedAssembly = HostEnvironment.Prepare(testAssembly, mutatedDirectory, targetAssemblyName);
        var accessor = SwitchAccessor.Bind(mutatedAssembly, original);
        var controller = new XunitFrontController(AppDomainSupport.Denied, testAssembly, shadowCopy: false);
        var discoveryOptions = TestFrameworkOptions.ForDiscovery();
        discoveryOptions.SetValue("xunit.discovery.PreEnumerateTheories", true);
        var discovery = new DiscoverySink();
        controller.Find(includeSourceInformation: false, discovery, discoveryOptions);
        discovery.Finished.Wait();
        if (discovery.Faults.Count > 0)
        {
            throw new InvalidOperationException($"xunit がテストの発見中に異常を報告し、テストの欠落を否定できない: {string.Join(" / ", discovery.Faults)}");
        }

        var (order, byId) = TestSelection.Index(discovery.TestCases, c => c.UniqueID);
        var executionOptions = TestFrameworkOptions.ForExecution();
        executionOptions.SetValue("xunit.execution.DisableParallelization", true);
        executionOptions.SetValue("xunit.execution.MaxParallelThreads", 1);
        executionOptions.SetValue("xunit.execution.SynchronousMessageReporting", true);
        return new XunitTestHost(controller, accessor, order, byId, executionOptions);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Discover() => order;

    /// <inheritdoc />
    public WorkerResponse Baseline(WorkerRequest.Baseline request)
    {
        var testIds = request.TestIds;
        if (TestSelection.Problem(testIds, byId.ContainsKey) is { } problem)
        {
            return new WorkerResponse.Failed(problem);
        }

        accessor.StartCoverage();
        var ledger = new BaselineLedger(accessor, testIds, id => byId[id].DisplayName, request.AttributeCoverage);
        var sink = new CoverageSink(ledger);
        controller.RunTests(testIds.Select(id => byId[id]).ToList(), sink, executionOptions);
        sink.Finished.Wait();
        accessor.Activate(-1, long.MaxValue);
        return ledger.Response();
    }

    /// <inheritdoc />
    public WorkerResponse Run(WorkerRequest.Run request)
    {
        if (TestSelection.Problem(request.TestIds, byId.ContainsKey) is { } problem)
        {
            return new WorkerResponse.Failed(problem);
        }

        var stopwatch = Stopwatch.StartNew();
        var cases = request.TestIds.Select(id => byId[id]).ToList();
        if (!HostEnvironment.IsPreactivated)
        {
            accessor.Activate(request.MutantId, request.HitLimit ?? long.MaxValue);
        }

        var observation = new RunObservation(request.TestIds);
        var sink = new MutantRunSink(accessor, observation, failFast: !request.AllFailures);
        controller.RunTests(cases, sink, executionOptions);
        sink.Finished.Wait();
        var reached = accessor.TakeReached();
        if (!HostEnvironment.IsPreactivated)
        {
            accessor.Activate(-1, long.MaxValue);
        }

        return RunOutcomes.Settle(observation, stopwatch.Elapsed.TotalMilliseconds, reached);
    }

    /// <inheritdoc />
    public void Dispose() => controller.Dispose();
}
