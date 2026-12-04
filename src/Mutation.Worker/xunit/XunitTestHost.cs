using System.Diagnostics;
using Mutation.Protocol;
using Xunit;
using Xunit.Abstractions;
using System.Runtime.Loader;

namespace Mutation.Worker;

/// <summary>xunit v2 のテスト assembly を常駐で繰り返し実行するホスト</summary>
/// <remarks>テストの一意識別子は ITestCase.UniqueID。theory を前もって展開し、データ行ごとに別の識別子にする</remarks>
public sealed partial class XunitTestHost : ITestHost
{
    /// <summary>xunit v2 の常駐実行の入口</summary>
    private readonly XunitFrontController controller;

    /// <summary>変異 assembly の切替クラスへの操作</summary>
    private readonly SwitchAccessor accessor;

    /// <summary>発見順のテストの一意識別子</summary>
    private readonly IReadOnlyList<string> order;

    /// <summary>一意識別子から test case への対応</summary>
    private readonly Dictionary<string, ITestCase> byId;

    /// <summary>全件走査に使う、配備したテスト assembly の並列設定</summary>
    private readonly ITestFrameworkExecutionOptions fullOptions;

    /// <summary>テスト境界で被覆や予算を帰属させる実行の直列設定</summary>
    private readonly ITestFrameworkExecutionOptions serialOptions;

    private readonly Lazy<string?> independent;

    /// <summary>一件ずつの実行で照合する process の状態の基準</summary>
    private readonly WalkState walk;

    /// <summary>切替コードのない元の assembly を使う対照か</summary>
    private readonly bool original;

    private XunitTestHost(
        XunitFrontController controller,
        SwitchAccessor accessor,
        IReadOnlyList<string> order,
        Dictionary<string, ITestCase> byId,
        TestAssemblyConfiguration configuration,
        Lazy<string?> independent,
        WalkState walk,
        bool original
    )
    {
        this.controller = controller;
        this.accessor = accessor;
        this.order = order;
        this.byId = byId;
        fullOptions = TestFrameworkOptions.ForExecution(configuration);
        serialOptions = TestFrameworkOptions.ForExecution(configuration);
        serialOptions.SetValue("xunit.execution.DisableParallelization", true);
        serialOptions.SetValue("xunit.execution.MaxParallelThreads", 1);
        serialOptions.SetValue("xunit.execution.SynchronousMessageReporting", true);
        this.independent = independent;
        this.walk = walk;
        this.original = original;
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
        var configuration = ConfigReader.Load(testAssembly, null);
        var discoveryOptions = TestFrameworkOptions.ForDiscovery(configuration);
        discoveryOptions.SetValue("xunit.discovery.PreEnumerateTheories", true);
        var discovery = new DiscoverySink();
        controller.Find(includeSourceInformation: false, discovery, discoveryOptions);
        discovery.Finished.Wait();
        if (discovery.Faults.Count > 0)
        {
            throw new InvalidOperationException($"xunit がテストの発見中に異常を報告し、テストの欠落を否定できない: {string.Join(" / ", discovery.Faults)}");
        }

        var (order, byId) = TestSelection.Index(discovery.TestCases, c => c.UniqueID);
        var independent = new Lazy<string?>(() => !original && AssemblyLoadContext.Default.Assemblies
            .FirstOrDefault(a => !a.IsDynamic && a.Location == testAssembly) is { } tests
                ? IndependentFacts.Fingerprint(mutatedAssembly, tests, order.Count) : null);
        var walk = new WalkState(() => new StateFingerprint(testAssembly, targetAssemblyName));
        return new XunitTestHost(controller, accessor, order, byId, configuration, independent, walk, original);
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

        if (request.RecordOrder && !request.AttributeCoverage)
        {
            return new WorkerResponse.Failed("the execution order is recorded only by a serial control that attributes coverage");
        }

        accessor.StartCoverage();
        var fingerprint = request.CheckIndependence ? independent.Value : null;
        var started = Stopwatch.GetTimestamp();
        var attribute = request.AttributeCoverage || fingerprint is not null;
        var ledger = new BaselineLedger(accessor, testIds, id => byId[id].DisplayName, attribute);
        var sink = new CoverageSink(ledger);
        var recorder = new OrderSink(sink);
        controller.RunTests(testIds.Select(id => byId[id]).ToList(), attribute ? recorder : new SerializedSink(sink), attribute ? serialOptions : fullOptions);
        sink.Finished.Wait();
        accessor.Activate(-1, long.MaxValue);
        var response = ledger.Response();
        if (request.RecordOrder && response is WorkerResponse.Baselined recorded)
        {
            response = recorded with { ExecutionOrder = recorder.Order, SharedFixtureTests = SharedFixture(testIds) };
        }

        return fingerprint is not null && response is WorkerResponse.Baselined result
            ? result with { IndependenceFingerprint = fingerprint, BatchMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds }
            : response;
    }

    /// <inheritdoc />
    public WorkerResponse Run(WorkerRequest.Run request)
    {
        if (request.IndependenceFingerprint is { } fingerprint && fingerprint != independent.Value)
        {
            return new WorkerResponse.Failed("the loaded test and target assemblies do not qualify for independent execution");
        }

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
        var native = request.RequireFullRoster && request.IndependenceFingerprint is null && request.HitLimit is null;
        controller.RunTests(cases, native ? new SerializedSink(sink) : sink, native ? fullOptions : serialOptions);
        sink.Finished.Wait();
        var reached = accessor.TakeReached();
        if (!HostEnvironment.IsPreactivated)
        {
            accessor.Activate(-1, long.MaxValue);
        }

        var response = RunOutcomes.Settle(observation, stopwatch.Elapsed.TotalMilliseconds, reached);
        return request.IndependenceFingerprint is not null && response is WorkerResponse.RunCompleted result
            ? result with { IndependenceFingerprint = independent.Value }
            : response;
    }

    /// <inheritdoc />
    public void Dispose() => controller.Dispose();

    /// <summary>テストコレクション間の同期を増やさず、台帳への通知だけを直列化する</summary>
    private sealed class SerializedSink(IMessageSink target) : IMessageSink
    {
        private readonly object gate = new();

        public bool OnMessage(IMessageSinkMessage message)
        {
            lock (gate) return target.OnMessage(message);
        }
    }
}
