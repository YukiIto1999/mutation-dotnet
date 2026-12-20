using System.Diagnostics;
using System.Reflection;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>VSTest adapter(NUnit / MSTest)を自 process に載せて繰り返し実行するホスト</summary>
/// <remarks>テストの一意識別子は TestCase.Id の Guid の既定の文字列表現</remarks>
public sealed partial class VstestTestHost : ITestHost
{
    /// <summary>対応する adapter assembly の file 名</summary>
    private static readonly string[] AdapterFiles =
    [
        "NUnit3.TestAdapter.dll",
        "Microsoft.VisualStudio.TestPlatform.MSTest.TestAdapter.dll",
    ];

    /// <summary>変異 assembly の切替クラスへの操作</summary>
    private readonly SwitchAccessor accessor;

    /// <summary>実行のたびに executor を作る工場</summary>
    private readonly Func<ITestExecutor> executorFactory;

    /// <summary>発見順のテストの一意識別子</summary>
    private readonly IReadOnlyList<string> order;

    /// <summary>一意識別子から test case への対応</summary>
    private readonly Dictionary<string, TestCase> byId;

    /// <summary>テスト assembly の絶対 path</summary>
    private readonly string testAssembly;

    /// <summary>切替コードのない元の assembly を使う対照か</summary>
    private readonly bool original;

    /// <summary>証明付き共有実行の単位の実行。VSTest の単位は test class</summary>
    private readonly UnitWalk units;

    // adapter の executor は Cancel 後に再利用できないため、実行のたびに作り直す
    private VstestTestHost(
        SwitchAccessor accessor,
        Func<ITestExecutor> executorFactory,
        IReadOnlyList<string> order,
        Dictionary<string, TestCase> byId,
        string testAssembly,
        WalkState walk,
        bool original
    )
    {
        this.accessor = accessor;
        this.executorFactory = executorFactory;
        this.order = order;
        this.byId = byId;
        this.testAssembly = testAssembly;
        this.original = original;
        units = new UnitWalk(accessor, walk, (ids, _, starting) => Unit(ids, starting));
    }

    /// <summary>test case の一意識別子</summary>
    /// <param name="testCase">adapter が発見か報告した test case</param>
    /// <returns>TestCase.Id の文字列表現</returns>
    public static string Id(TestCase testCase) => testCase.Id.ToString();

    /// <summary>directory に置かれた対応 adapter の path。なければ不在</summary>
    /// <param name="directory">テスト assembly の directory</param>
    /// <returns>読み込める adapter assembly の絶対 path</returns>
    public static string? AdapterPath(string directory) =>
        AdapterFiles.Select(file => Path.Combine(directory, file)).FirstOrDefault(File.Exists);

    /// <summary>assembly の読込先の差し替えと adapter の読込とテスト発見によるホストの開設</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="mutatedDirectory">変異 assembly の置き場</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="adapterPath">adapter assembly の絶対 path</param>
    /// <param name="original">切替コードのない元の assembly を使う対照か</param>
    /// <param name="exclusion">発見した名簿から除くテストの trait の条件</param>
    /// <returns>実行準備の整ったホスト</returns>
    public static VstestTestHost Open(
        string testAssembly,
        string mutatedDirectory,
        string targetAssemblyName,
        string adapterPath,
        bool original,
        IReadOnlyList<ExcludedTrait> exclusion
    )
    {
        var mutatedAssembly = HostEnvironment.Prepare(testAssembly, mutatedDirectory, targetAssemblyName);
        var accessor = SwitchAccessor.Bind(mutatedAssembly, original);
        var adapter = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(adapterPath);
        var discoverer = Instantiate<ITestDiscoverer>(adapter);
        var sink = new VstestSession.CaseSink();
        discoverer.DiscoverTests([testAssembly], VstestSession.Context(), VstestSession.Logger, sink);
        var (order, byId, excluded) = TestSelection.Index(
            sink.Cases, Id, testCase => testCase.Traits.Select(trait => KeyValuePair.Create(trait.Name, trait.Value)), exclusion);
        var walk = new WalkState(() => new StateFingerprint(testAssembly, targetAssemblyName));
        return new VstestTestHost(accessor, () => Instantiate<ITestExecutor>(adapter), order, byId, testAssembly, walk, original)
        {
            Excluded = excluded,
        };
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Discover() => order;

    /// <inheritdoc />
    public int Excluded { get; private init; }

    /// <inheritdoc />
    public WorkerResponse Baseline(WorkerRequest.Baseline request)
    {
        var testIds = request.TestIds;
        if (TestSelection.Problem(testIds, byId.ContainsKey) is { } problem)
        {
            return new WorkerResponse.Failed(problem);
        }

        if (request.RecordOrder)
        {
            return request.AttributeCoverage
                ? units.Baseline(ClassUnits(testIds), id => byId[id].DisplayName, Shared(testIds))
                : new WorkerResponse.Failed("the execution order is recorded only by a serial control that attributes coverage");
        }

        accessor.StartCoverage();
        var ledger = new BaselineLedger(accessor, testIds, id => byId[id].DisplayName, request.AttributeCoverage);
        var recorder = new VstestCoverageRecorder(ledger);
        if (request.AttributeCoverage)
        {
            // adapter の RecordStart の先送りによる誤帰属を防ぐため review の被覆収集に限った単独実行
            foreach (var id in testIds)
            {
                Execute([byId[id]], recorder);
            }
        }
        else
        {
            Execute(Cases(testIds), recorder);
        }

        ledger.Finish();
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
        var cases = Cases(request.TestIds);
        if (!HostEnvironment.IsPreactivated)
        {
            accessor.Activate(request.MutantId, request.HitLimit ?? long.MaxValue);
        }

        var observation = new RunObservation(request.TestIds);
        Execute(cases, new VstestRunRecorder(accessor, observation));
        var reached = accessor.TakeReached();
        if (!HostEnvironment.IsPreactivated)
        {
            accessor.Activate(-1, long.MaxValue);
        }

        return RunOutcomes.Settle(observation, stopwatch.Elapsed.TotalMilliseconds, reached);
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    /// <summary>一つの executor による選択テストの一括実行</summary>
    /// <param name="cases">一つの fixture 境界で実行するテストの列</param>
    /// <param name="recorder">テストの進行を受け取る記録先</param>
    private void Execute(IEnumerable<TestCase> cases, VstestRecorder recorder) =>
        executorFactory().RunTests(cases, VstestSession.Context(), recorder);

    /// <summary>一回の executor 呼び出しに渡すテストの準備</summary>
    /// <param name="ids">選択済みテストの要求順の識別子</param>
    /// <returns>fixture を分割しない選択の列</returns>
    private List<TestCase> Cases(IReadOnlyList<string> ids) => ids.Select(id => byId[id]).ToList();

    /// <summary>adapter assembly からの契約実装の生成</summary>
    private static TContract Instantiate<TContract>(Assembly adapter)
        where TContract : class
    {
        var type =
            adapter.GetTypes().FirstOrDefault(t => !t.IsAbstract && typeof(TContract).IsAssignableFrom(t))
            ?? throw new InvalidOperationException($"{adapter.FullName} に {typeof(TContract).Name} の実装がない");
        return (TContract)Activator.CreateInstance(type)!;
    }
}
