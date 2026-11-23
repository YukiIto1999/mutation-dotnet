using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform の実行体を自 process で server mode として繰り返し起動するホスト</summary>
/// <remarks>
/// テストの一意識別子は server mode の node の uid。成功・失敗は終了コードでなく node ごとの実行状態から決める
/// 実行体が自 process に残ったまま戻らなければ、以後の指示を失敗にして worker の作り直しに委ねる
/// </remarks>
public sealed class PlatformTestHost : ITestHost
{
    /// <summary>テスト実行体の entry point</summary>
    private readonly MethodInfo entryPoint;

    /// <summary>変異 assembly の切替クラスへの操作</summary>
    private readonly SwitchAccessor accessor;

    /// <summary>テスト assembly の絶対 path</summary>
    private readonly string testAssembly;

    /// <summary>毎回の実行に付ける共通引数</summary>
    private readonly string[] commonArguments;

    /// <summary>発見順の uid と uid から発見したテストへの対応。初回の参照まで不在</summary>
    private (IReadOnlyList<string> Order, Dictionary<string, DiscoveredTest> ById)? index;

    /// <summary>以前の session の実行体が戻らず残っているときの理由。健全なら不在</summary>
    private string? stuck;

    private PlatformTestHost(
        MethodInfo entryPoint,
        SwitchAccessor accessor,
        string testAssembly,
        PlatformFlavor flavor,
        string resultsDirectory
    )
    {
        this.entryPoint = entryPoint;
        this.accessor = accessor;
        this.testAssembly = testAssembly;
        commonArguments =
        [
            "--no-ansi",
            "--results-directory",
            resultsDirectory,
            .. flavor.CommonArguments,
        ];
    }

    /// <summary>assembly の読込先の差し替えと実行体の入口の取得によるホストの開設</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="mutatedDirectory">変異 assembly の置き場</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="resultsDirectory">実行体が成果物を書く directory</param>
    /// <param name="original">切替コードのない元の assembly を使う対照か</param>
    /// <returns>実行準備の整ったホスト</returns>
    public static PlatformTestHost Open(
        string testAssembly,
        string mutatedDirectory,
        string targetAssemblyName,
        string resultsDirectory,
        bool original
    )
    {
        var mutatedAssembly = HostEnvironment.Prepare(testAssembly, mutatedDirectory, targetAssemblyName);
        var accessor = SwitchAccessor.Bind(mutatedAssembly, original);
        Environment.SetEnvironmentVariable("TESTINGPLATFORM_TELEMETRY_OPTOUT", "1");
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(testAssembly);
        var entryPoint =
            assembly.EntryPoint ?? throw new InvalidOperationException($"{testAssembly} に entry point がない");
        Directory.CreateDirectory(resultsDirectory);
        var flavor = PlatformFlavor.Detect(Path.GetDirectoryName(testAssembly) ?? ".");
        return new PlatformTestHost(entryPoint, accessor, testAssembly, flavor, resultsDirectory);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Discover() => Index().Order;

    /// <inheritdoc />
    /// <remarks>元の対照は要求全体を一つの session で実行する。不活性版ではテストごとに session を開き、被覆を帰属させる</remarks>
    public WorkerResponse Baseline(IReadOnlyList<string> testIds)
    {
        var byId = Index().ById;
        if (Refusal(testIds, byId) is { } refusal)
        {
            return refusal;
        }

        accessor.StartCoverage();
        var ledger = new BaselineLedger(accessor, testIds, id => byId[id].DisplayName);
        if (!accessor.CanActivate)
        {
            return OriginalBaseline(testIds, byId, ledger);
        }

        foreach (var id in testIds)
        {
            ledger.Start(id);
            var stopwatch = Stopwatch.StartNew();
            var run = Session([byId[id]], stopAtFirstFailure: false);
            var elapsed = stopwatch.Elapsed.TotalMilliseconds;
            var results = run.Events.Where(e => e.State != "in-progress").ToArray();
            foreach (var other in run.Events.Where(e => e.Uid != id).Select(e => e.Uid).Distinct(StringComparer.Ordinal))
            {
                ledger.Fault($"要求していないテスト {other} の結果が届いた");
            }

            foreach (var fault in run.Faults)
            {
                ledger.Fault(fault);
            }

            var own = results.Where(e => e.Uid == id).ToArray();
            if (own.Length == 0)
            {
                ledger.Settle(id, elapsed, null);
            }

            foreach (var result in own)
            {
                ledger.Settle(id, elapsed, State(result.State));
                elapsed = 0;
            }

            if (stuck is not null)
            {
                break;
            }
        }

        ledger.Finish();
        accessor.Activate(-1, long.MaxValue);
        return ledger.Response();
    }

    /// <summary>変異実行と同じ一つの session で、元の fixture の寿命を保った成功の確認</summary>
    private WorkerResponse OriginalBaseline(IReadOnlyList<string> ids, Dictionary<string, DiscoveredTest> byId, BaselineLedger ledger)
    {
        var original = Session(ids.Select(id => byId[id]).ToArray(), stopAtFirstFailure: false);
        foreach (var fault in original.Faults)
        {
            ledger.Fault(fault);
        }

        foreach (var result in original.Events.Where(result => result.State != "in-progress"))
        {
            ledger.Settle(result.Uid, 0, State(result.State));
        }

        ledger.Finish();
        return ledger.Response();
    }

    /// <inheritdoc />
    public WorkerResponse Run(WorkerRequest.Run request)
    {
        var byId = Index().ById;
        if (Refusal(request.TestIds, byId) is { } refusal)
        {
            return refusal;
        }

        var stopwatch = Stopwatch.StartNew();
        if (!HostEnvironment.IsPreactivated)
        {
            accessor.Activate(request.MutantId, request.HitLimit ?? long.MaxValue);
        }

        var run = Session(request.TestIds.Select(id => byId[id]).ToArray(), stopAtFirstFailure: !request.AllFailures);
        var tripped = accessor.TakeHitLimitTripped();
        var reached = accessor.TakeReached();
        if (!HostEnvironment.IsPreactivated)
        {
            accessor.Activate(-1, long.MaxValue);
        }

        var observation = new RunObservation(request.TestIds);
        foreach (var fault in run.Faults)
        {
            observation.Fault(fault);
        }

        foreach (var platformEvent in run.Events)
        {
            Observe(observation, platformEvent, tripped);
        }

        return RunOutcomes.Settle(observation, stopwatch.Elapsed.TotalMilliseconds, reached);
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    /// <summary>server mode の実行状態一件の観測への記録</summary>
    /// <remarks>timed-out はテスト単位の時間予算の超過なので probe 上限超過と同じ扱いにする。canceled は結果を得られなかったものとして開始だけを残す</remarks>
    private static void Observe(RunObservation observation, PlatformEvent platformEvent, bool tripped)
    {
        var uid = platformEvent.Uid;
        if (platformEvent.IsFailure)
        {
            observation.Fail(
                uid,
                platformEvent.DisplayName,
                platformEvent.State == "timed-out"
                    || tripped
                    || platformEvent.Detail.Contains(InjectionContract.HitLimitMarker, StringComparison.Ordinal)
            );
            return;
        }

        switch (platformEvent.State)
        {
            case "passed":
                observation.Pass(uid);
                break;
            case "skipped":
                observation.Skip(uid);
                break;
            default:
                observation.Start(uid);
                break;
        }
    }

    /// <summary>server mode の実行状態から baseline の結果の種別への写像</summary>
    private static TestResultKind? State(string state) =>
        state switch
        {
            "passed" => TestResultKind.Passed,
            "failed" or "error" or "timed-out" => TestResultKind.Failed,
            "skipped" => TestResultKind.Skipped,
            _ => null,
        };

    /// <summary>要求を受け付けない理由の応答。実行体が残っているか、選択に問題があれば存在</summary>
    private WorkerResponse.Failed? Refusal(IReadOnlyList<string> testIds, Dictionary<string, DiscoveredTest> byId)
    {
        if (stuck is not null)
        {
            return new WorkerResponse.Failed(stuck);
        }

        return TestSelection.Problem(testIds, byId.ContainsKey) is { } problem ? new WorkerResponse.Failed(problem) : null;
    }

    /// <summary>一回の session の実行。実行体が戻らなければ以後の指示を断る印を残す</summary>
    private PlatformRun Session(IReadOnlyList<DiscoveredTest> tests, bool stopAtFirstFailure)
    {
        var run = PlatformSession.Run(entryPoint, commonArguments, tests, stopAtFirstFailure);
        if (run.Stuck)
        {
            stuck = "以前の実行でテスト実行体が終わらず自 process に残っているため、このホストでは実行できない";
        }

        return run;
    }

    /// <summary>発見済みテストの索引。初回だけ子 process で発見し、uid の重複があれば失敗させる</summary>
    private (IReadOnlyList<string> Order, Dictionary<string, DiscoveredTest> ById) Index() =>
        index ??= TestSelection.Index(PlatformDiscovery.List(testAssembly), t => t.Uid);
}
