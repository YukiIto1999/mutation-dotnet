using System.Diagnostics;
using System.Reflection;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform の実行体を自 process で server mode として繰り返し起動するホスト</summary>
/// <remarks>
/// テストの一意識別子は server mode の node の uid。成功・失敗は終了コードでなく node ごとの実行状態から決める
/// 実行体が自 process に残ったまま戻らなければ、以後の指示を失敗にして worker の作り直しに委ねる
/// </remarks>
public sealed partial class PlatformTestHost : ITestHost
{
    /// <summary>テスト実行体の entry point</summary>
    private readonly MethodInfo entryPoint;

    /// <summary>変異 assembly の切替クラスへの操作</summary>
    private readonly SwitchAccessor accessor;

    /// <summary>テスト assembly の絶対 path</summary>
    private readonly string testAssembly;

    /// <summary>発見の子 process にも読み込ませる対象 DLL</summary>
    private readonly string targetPath;

    /// <summary>毎回の実行に付ける共通引数</summary>
    private readonly string[] commonArguments;

    /// <summary>選択前の発見名簿との照合に対応するテスト基盤</summary>
    private readonly TUnitRoster? nativeRoster;

    /// <summary>選択なしの全件 session を名簿の実行に使える基盤。trait で除くテストがあれば、選択なしの session は除いたテストも走らせるため不在</summary>
    private readonly TUnitRoster? unfilteredRoster;

    /// <summary>発見した名簿から除くテストの trait の条件</summary>
    private readonly IReadOnlyList<ExcludedTrait> exclusion;

    /// <summary>名簿から除く TUnit の明示テストの判別。TUnit のテストでなければ不在</summary>
    private readonly TUnitExplicit? explicitTests;

    /// <summary>発見順の uid、uid から発見したテストへの対応、trait で除いた件数。初回の参照まで不在</summary>
    private (
        IReadOnlyList<string> Order,
        Dictionary<string, DiscoveredTest> ById,
        int Excluded
    )? index;

    /// <summary>以前の session の実行体が戻らず残っているときの理由。健全なら不在</summary>
    private string? stuck;

    /// <summary>証明付き共有実行の session に付ける引数。session の中を直列にできない基盤では不在</summary>
    private readonly string[]? serialArguments;

    /// <summary>証明付き共有実行の単位の実行</summary>
    private readonly UnitWalk units;

    private PlatformTestHost(
        MethodInfo entryPoint,
        SwitchAccessor accessor,
        string testAssembly,
        string targetPath,
        PlatformFlavor flavor,
        string resultsDirectory,
        WalkState walk,
        IReadOnlyList<ExcludedTrait> exclusion
    )
    {
        this.entryPoint = entryPoint;
        this.accessor = accessor;
        this.testAssembly = testAssembly;
        this.targetPath = targetPath;
        nativeRoster = TUnitRoster.Bind(entryPoint.Module.Assembly);
        explicitTests = TUnitExplicit.Bind(entryPoint.Module.Assembly);
        this.exclusion = exclusion;
        unfilteredRoster = exclusion.Count == 0 ? nativeRoster : null;
        commonArguments =
        [
            "--no-ansi",
            "--results-directory",
            resultsDirectory,
            .. flavor.CommonArguments,
        ];
        serialArguments = flavor.SerialArguments is { } serial
            ? [.. commonArguments, .. serial]
            : null;
        units = new UnitWalk(
            accessor,
            walk,
            Unit,
            flavor.DiscoversOncePerProcess ? new UnitHooks(Prime, nativeRoster?.BindOwner()) : null
        );
    }

    /// <summary>assembly の読込先の差し替えと実行体の入口の取得によるホストの開設</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="mutatedDirectory">変異 assembly の置き場</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="resultsDirectory">実行体が成果物を書く directory</param>
    /// <param name="instruction">対象の切替クラスが起動時に従ったはずの指示。切替コードのない元の assembly を使う対照では不在</param>
    /// <param name="exclusion">発見した名簿から除くテストの trait の条件</param>
    /// <returns>実行準備の整ったホスト</returns>
    public static PlatformTestHost Open(
        string testAssembly,
        string mutatedDirectory,
        string targetAssemblyName,
        string resultsDirectory,
        string? instruction,
        IReadOnlyList<ExcludedTrait> exclusion
    )
    {
        var mutatedAssembly = HostEnvironment.Prepare(
            testAssembly,
            mutatedDirectory,
            targetAssemblyName
        );
        if (
            HostEnvironment.RunsInTestDeployment
            && (
                mutatedAssembly.Location
                    != Path.Combine(
                        Path.GetDirectoryName(testAssembly)!,
                        targetAssemblyName + ".dll"
                    )
                || mutatedAssembly.ManifestModule.ModuleVersionId
                    != HostEnvironment
                        .OfFile(Path.Combine(mutatedDirectory, targetAssemblyName + ".dll"))
                        .Mvid
            )
        )
        {
            throw new InvalidOperationException(
                $"テストの配備先に指定した対象 DLL が読み込まれていない: {mutatedAssembly.Location}"
            );
        }
        var entryPoint = HostEnvironment.OpenPlatformEntry(testAssembly);
        var accessor = SwitchAccessor.Bind(mutatedAssembly, instruction);
        Environment.SetEnvironmentVariable("TESTINGPLATFORM_TELEMETRY_OPTOUT", "1");
        Directory.CreateDirectory(resultsDirectory);
        var flavor = PlatformFlavor.Detect(Path.GetDirectoryName(testAssembly)!);
        var walk = new WalkState(() => new StateFingerprint(testAssembly, targetAssemblyName));
        return new PlatformTestHost(
            entryPoint,
            accessor,
            testAssembly,
            mutatedAssembly.Location,
            flavor,
            resultsDirectory,
            walk,
            exclusion
        );
    }

    /// <summary>実行時の全テストを UID 付きで通知し、選択なしの session の名簿が対照の名簿と一致する TUnit ホスト</summary>
    internal bool SupportsUnfilteredRoster => unfilteredRoster is not null;

    /// <inheritdoc />
    public IReadOnlyList<string> Discover() => Index().Order;

    /// <inheritdoc />
    public int Excluded => Index().Excluded;

    /// <inheritdoc />
    public WorkerResponse Run(WorkerRequest.Run request)
    {
        var byId = Index().ById;
        if (Refusal(request.TestIds, byId) is { } refusal)
        {
            return refusal;
        }

        return Execute(request, request.TestIds.Select(id => byId[id]).ToArray());
    }

    /// <summary>全件の最終結果を対照の名簿で照合する新規ホストの走査</summary>
    /// <param name="request">全テストの完了を求める隔離実行</param>
    /// <param name="publish">CLI への途中結果の通知</param>
    /// <returns>名簿の一致を確認した判定</returns>
    internal WorkerResponse RunAll(
        WorkerRequest.Run request,
        Action<WorkerResponse.MatrixBatch> publish
    )
    {
        if (stuck is not null)
            return new WorkerResponse.Failed(stuck);
        if (request.MatrixRunId is not { } id)
            return Execute(request, null);
        if (
            !request.AllFailures
            || request.MutantId < 0
            || accessor.Preactivated != request.MutantId
        )
            return new WorkerResponse.Failed(
                "matrix receipts require the requested preactivated mutant"
            );
        return Execute(
            request,
            null,
            new PlatformMatrixStream(id, request.TestIds, accessor, publish)
        );
    }

    /// <summary>活性化した変異の実行観測</summary>
    /// <param name="request">判定に必要な証拠の指定</param>
    /// <param name="selection">テストの選択。全件走査では不在</param>
    /// <param name="stream">同じ活性化区間の途中結果の報告先</param>
    /// <returns>実行の判定</returns>
    private WorkerResponse Execute(
        WorkerRequest.Run request,
        IReadOnlyList<DiscoveredTest>? selection,
        PlatformMatrixStream? stream = null
    )
    {
        var stopwatch = Stopwatch.StartNew();
        accessor.BeginRun(request);
        var run =
            unfilteredRoster is not null && request.RequireFullRoster
                ? FullSession(request.TestIds, !request.AllFailures, stream)
                : Session(selection, stopAtFirstFailure: !request.AllFailures);
        var tripped = accessor.TakeHitLimitTripped();
        var reached = accessor.TakeReached() || stream?.Reached == true;
        accessor.EndRun();
        if (request is { AllFailures: true, RequireFullRoster: true })
        {
            PlatformRoster.Results(request.TestIds, run);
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

        var response = RunOutcomes.Settle(
            observation,
            stopwatch.Elapsed.TotalMilliseconds,
            reached
        );
        return stream is not null && response is WorkerResponse.RunCompleted final
            ? final with
            {
                MatrixRunId = request.MatrixRunId,
            }
            : response;
    }

    /// <inheritdoc />
    public void Dispose() { }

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
    private WorkerResponse.Failed? Refusal(
        IReadOnlyList<string> testIds,
        Dictionary<string, DiscoveredTest> byId
    )
    {
        if (stuck is not null)
        {
            return new WorkerResponse.Failed(stuck);
        }

        return TestSelection.Problem(testIds, byId.ContainsKey) is { } problem
            ? new WorkerResponse.Failed(problem)
            : null;
    }

    /// <summary>実行対象の絞り込み前の名簿を照合する全件 session</summary>
    /// <remarks>選択のない session で TUnit が走らせない明示テストは、名簿にも含めない</remarks>
    /// <param name="expected">元の対照の名簿</param>
    /// <param name="stopAtFirstFailure">要求した UID の失敗を観測した時点で残りを打ち切るか</param>
    /// <param name="stream">選択前の名簿を照合した session の途中報告先</param>
    /// <returns>発見と実行の双方で帰属を確認するための観測</returns>
    private PlatformRun FullSession(
        IReadOnlyList<string> expected,
        bool stopAtFirstFailure,
        PlatformMatrixStream? stream = null
    ) =>
        unfilteredRoster!.Observe(
            expected,
            () => Session(null, stopAtFirstFailure, stream),
            stream
        );

    /// <summary>一回の session の実行。実行体が戻らなければ以後の指示を断る印を残す</summary>
    private PlatformRun Session(
        IReadOnlyList<DiscoveredTest>? tests,
        bool stopAtFirstFailure,
        PlatformMatrixStream? stream = null,
        IReadOnlyList<string>? arguments = null
    )
    {
        var run = PlatformSession.Run(
            entryPoint,
            arguments ?? commonArguments,
            tests,
            stopAtFirstFailure,
            stream
        );
        if (run.Stuck)
        {
            stuck =
                "以前の実行でテスト実行体が終わらず自 process に残っているため、このホストでは実行できない";
        }

        return run;
    }

    /// <summary>発見済みテストの索引。初回だけ子 process で発見し、TUnit の明示テストと trait の除外の条件に一致するテストを除く。uid の重複があれば失敗させる</summary>
    /// <remarks>名簿は通常の起動で走るテストに揃える。明示テストと除いたテストは対照でも変異の検査でも走らせない</remarks>
    private (
        IReadOnlyList<string> Order,
        Dictionary<string, DiscoveredTest> ById,
        int Excluded
    ) Index() =>
        index ??= TestSelection.Index(
            PlatformDiscovery
                .List(testAssembly, targetPath, commonArguments)
                .Where(test => explicitTests?.Marks(test) != true),
            t => t.Uid,
            t => t.Traits,
            exclusion
        );
}
