using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>変異検査の workflow を port の代役だけで通す検査環境</summary>
/// <remarks>
/// 資源に触れない代役なので 取り消しや失敗を段階の途中に差し込める
/// 対象ごとの準備と継承の照合と生成と基準実行と変異の実行と判定の追記が 何に何回呼ばれたかの記録
/// 既定の応答は 全変異を名簿の先頭のテストが被覆し 実行した変異を全て検出する
/// </remarks>
internal sealed partial class FakePipeline
    : IMutantSource,
        IWorkerRuns,
        ISnapshots,
        IVerificationReports
{
    /// <summary>名簿の先頭のテストの表示名</summary>
    public const string TestName = "Calc.Add";

    /// <summary>対象 project の名前の列。並べた順に検査する</summary>
    private readonly string[] names;

    /// <summary>既定の基準実行の観測。変異の一覧が決まってから組み立てる</summary>
    private BaselineProfile? baseline;

    /// <summary>対象 project の名前を決めた検査環境</summary>
    /// <param name="names">対象 project の名前の列</param>
    public FakePipeline(params string[] names) => this.names = names;

    /// <summary>対象ごとの、変異 assembly に織り込む変異の一覧。空なら変異 assembly を作らない。連番 0 の一件だけが既定</summary>
    public IReadOnlyList<Mutant> Mutants { get; init; } = [MutantOf(0)];

    /// <summary>変異 assembly に織り込めない単体ソースの候補。<see cref="Engine"/> で判定する</summary>
    public IReadOnlyList<Mutant> SourceOnly { get; init; } = [];

    /// <summary>単体ソースの候補を判定する基準経路。既定は無い</summary>
    public ReplayReference? Engine { get; init; }

    /// <summary>前回の保存と追記の読み書き。既定はこの環境の代役</summary>
    public ISnapshots? Snapshots { get; init; }

    /// <summary>走行の出力先。相対 path の基準にもなる</summary>
    public string OutputDirectory { get; init; } = "/out";

    /// <summary>全対象の再利用の同一性。不在なら対象の名前から決まる値</summary>
    public ReuseIdentity? Identity { get; init; }

    /// <summary>schemata を組めなかった理由。不在なら組めた生成</summary>
    public string? SchemataFailure { get; init; }

    /// <summary>変異の生成の間に起きること。既定は何も起きない</summary>
    public Action OnGenerate { get; init; } = () => { };

    /// <summary>全対象の準備が持つ対象の compile。不在なら compile が分からない対象</summary>
    public CscInvocation? Subject { get; init; }

    /// <summary>配備済みのテスト実行体の種類。既定は分からない対象</summary>
    public NativeRunner? Deployed { get; init; }

    /// <summary>配備済みのテスト実行体からの、元の名簿の発見。既定は基準実行の観測の名簿</summary>
    public Func<Result<DiscoveredRoster, PipelineFailure>>? OnDiscover { get; init; }

    /// <summary>全対象の準備が持つ入力の見張り。既定は置き換わらない入力</summary>
    public IInputWatch Inputs { get; init; } = UnwatchedInputs.Instance;

    /// <summary>rollback で無効化された変異の連番</summary>
    public IReadOnlySet<MutantId> CompileErrors { get; init; } = new HashSet<MutantId>();

    /// <summary>基準実行の観測。既定は全変異を名簿の先頭のテストが被覆する観測</summary>
    public BaselineProfile Baseline
    {
        get => baseline ??= ProfileOf(Mutants);
        init => baseline = value;
    }

    /// <summary>対象の名前から、前回の保存との完全一致で再構築する結果への対応。既定は一致しない</summary>
    public Func<string, TargetResult?> OnRebuild { get; init; } = _ => null;

    /// <summary>対象の名前から、基準実行の結果への対応。既定は成功</summary>
    public Func<string, Result<BaselineProfile, PipelineFailure>>? OnObserve { get; init; }

    /// <summary>計画から、実行の結果への対応。既定は計画の全変異を検出</summary>
    public Func<IReadOnlyList<MutantPlan>, OrchestrationResult>? OnExecute { get; set; }

    /// <summary>計画と、判定の確定を伝える先を持つ実行の制御から、実行の結果への対応。<see cref="OnExecute"/> より優先する</summary>
    public Func<
        IReadOnlyList<MutantPlan>,
        ExecutionControl,
        OrchestrationResult
    >? OnControlled { get; set; }

    /// <summary>変異の一覧から、前回の保存から継承する判定への対応。既定は継承なし</summary>
    public Func<
        IReadOnlyList<Mutant>,
        IReadOnlyDictionary<MutantId, MutantVerdict>
    >? OnInherit { get; init; }

    /// <summary>変異の一覧から、前回の保存が記す検出テストの表示名への対応。既定は記録なし</summary>
    public Func<
        IReadOnlyList<Mutant>,
        IReadOnlyDictionary<MutantId, string>
    >? OnPriorKillers { get; init; }

    /// <summary>前回の検出テストを求められた回数</summary>
    public int PriorKillersRead { get; private set; }

    /// <summary>基準実行が受けた worker 数と、被覆を直列に辿るかの指定。呼び出しごとに一つ</summary>
    public List<(int Concurrency, bool Walk)> Observations { get; } = [];

    /// <summary>被覆を推定で使い、保存を読める review の、一本の lane で再検証なしの制御</summary>
    public static ExecutionSettings Review { get; } =
        new(1, false, false, false, VerificationMode.Review);

    /// <summary>準備が受けた実行の制御と worker の host と置き場。呼び出しごとに一つ</summary>
    public List<(
        ExecutionSettings Execution,
        WorkerHost Host,
        RunLayout Layout
    )> Prepared { get; } = [];

    /// <summary>基準実行と変異の実行が受けた起動情報。呼び出しごとに一つ</summary>
    public List<WorkerLaunchPlan> Launches { get; } = [];

    /// <summary>この環境が worker を起動する host。読むたびに別の値を返すので、走行が一度だけ読んで使い回すかを見分けられる</summary>
    public WorkerHost Host => new("/host/dotnet", $"/worker-{++HostReads}/Mutation.Worker.dll");

    /// <inheritdoc />
    public Task<Result<DiscoveredRoster, PipelineFailure>> DiscoverOriginalAsync(
        WorkerLaunchPlan launch,
        CancellationToken cancellation
    ) =>
        Task.FromResult(
            OnDiscover is { } behavior
                ? behavior()
                : Result.Succeeded(new DiscoveredRoster(Baseline.Roster.Ids, 0))
        );

    /// <summary>host を読まれた回数</summary>
    public int HostReads { get; private set; }

    /// <summary>変異を生成した対象の名前</summary>
    public List<string> Generated { get; } = [];

    /// <summary>前回の保存との照合を求められた対象の名前</summary>
    public List<string> Consulted { get; } = [];

    /// <summary>基準実行を求められた対象の名前</summary>
    public List<string> Observed { get; } = [];

    /// <summary>変異の実行を求められた計画の呼び出しごとの列</summary>
    public List<IReadOnlyList<MutantPlan>> Executed { get; } = [];

    /// <summary>判定の継承が受けた今回の入力と観測。呼び出しごとに一つ</summary>
    public List<InheritanceQuery> Inherited { get; } = [];

    /// <summary>対象の指定の列</summary>
    /// <returns>対象 project の名前ごとの指定</returns>
    public IReadOnlyList<TargetProjects> TargetRequests() =>
        names
            .Select(name => new TargetProjects(
                $"/work/{name}/{name}.csproj",
                $"/work/{name}/{name}.Tests.csproj",
                "Debug"
            ))
            .ToArray();

    /// <summary>この環境の代役を全ての port に使った workflow</summary>
    public RunMutationTesting Workflow => WorkflowOf(this);

    /// <summary>変異一式の提供と報告の書き出しを差し替え、他の port にはこの環境を使った workflow</summary>
    /// <param name="source">変異一式の提供</param>
    /// <param name="written">報告の書き出し。不在ならこの環境</param>
    /// <returns>差し替えた port を使う workflow</returns>
    public RunMutationTesting WorkflowOf(
        IMutantSource source,
        IVerificationReports? written = null
    ) => new(source, this, Snapshots ?? this, written ?? this, Engine);

    /// <summary>判定まで進む一対象の走行の、対象の確定結果</summary>
    /// <param name="execution">実行と判定の制御</param>
    /// <param name="withBaseline">前回実行の保存から判定を継承するか</param>
    /// <param name="progress">進行の通知の記録先</param>
    /// <param name="cancellation">走行の取り消し</param>
    /// <returns>唯一の対象の確定結果</returns>
    public async Task<TargetResult> JudgeAsync(
        ExecutionSettings execution,
        bool withBaseline = false,
        List<RunProgress>? progress = null,
        CancellationToken cancellation = default
    )
    {
        var run = await Workflow.ExecuteAsync(
            Request(withBaseline, execution),
            reported => progress?.Add(reported),
            cancellation
        );
        return run.IsFailed(out var failure, out var result)
            ? throw new InvalidOperationException(failure.Failure.ToString())
            : result.Completed.Single();
    }

    /// <summary>名簿の先頭のテストだけを持つ名簿</summary>
    public static TestRoster Roster { get; } = new(["test-0"], [10]);

    /// <summary>連番だけが違う、一つのソースの変異</summary>
    /// <param name="id">変異の連番</param>
    /// <returns>static 文脈にない変異</returns>
    public static Mutant MutantOf(int id) =>
        new(
            new MutantId(id),
            "BinaryOperatorMutator",
            "/work/Target.cs",
            new SourceSpan(1, 30, 1, 35),
            "a + b",
            "a - b",
            false
        );

    /// <summary>指定の変異を名簿の先頭のテストが被覆する基準実行の観測</summary>
    /// <param name="covered">被覆される変異</param>
    /// <returns>名簿と被覆を持つ観測</returns>
    public static BaselineProfile ProfileOf(IEnumerable<Mutant> covered) =>
        new(
            [new TestCaseInfo(new TestIndex(0), TestName, 1)],
            Roster,
            new CoverageMap(
                covered.ToDictionary(m => m.Id, _ => (IReadOnlyList<TestIndex>)[new TestIndex(0)]),
                new HashSet<MutantId>(),
                null
            ),
            1
        );

    /// <summary>前回の保存から再構築された体の、全変異を検出した確定結果</summary>
    /// <param name="name">対象 project の名前</param>
    /// <param name="mutants">対象の変異の一覧</param>
    /// <returns>全変異が検出の確定結果</returns>
    public static TargetResult RebuiltResult(string name, IReadOnlyList<Mutant> mutants) =>
        new(
            name,
            mutants,
            mutants.ToDictionary(m => m.Id, _ => (MutantVerdict)new MutantVerdict.Killed(TestName)),
            [],
            TargetTimings.None,
            [],
            0,
            new Dictionary<MutantId, DetectionRow>()
        );

    /// <summary>この環境の対象を検査する要求。同一性へ畳む設定は継承を使うかによらず添える</summary>
    /// <param name="withBaseline">前回実行の保存から判定を継承するか</param>
    /// <param name="execution">実行と判定の制御。既定は一本の lane で再検証なし</param>
    /// <returns>変異対象を絞らない一回の検査の入力</returns>
    public RunRequest Request(bool withBaseline = false, ExecutionSettings? execution = null) =>
        new(
            TargetRequests(),
            new MutationSelection([], null, false, [], []),
            execution ?? new ExecutionSettings(1, false, false, false),
            OutputDirectory,
            withBaseline
        );

    /// <inheritdoc />
    public Task<
        Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure>
    > PrepareAsync(
        IReadOnlyList<TargetProjects> targets,
        RunLayout layout,
        ExecutionSettings execution,
        WorkerHost host,
        CancellationToken cancellation = default
    )
    {
        Prepared.Add((execution, host, layout));
        var prepared = targets
            .Zip(names)
            .Select(pair => PreparedOf(pair.First, pair.Second))
            .ToList();
        Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure> succeeded =
            Result.Succeeded<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>>(prepared);
        return Task.FromResult(succeeded);
    }

    /// <inheritdoc />
    public Task<Result<BaselineProfile, PipelineFailure>> ObserveAsync(
        WorkerLaunchPlan launch,
        int concurrency,
        VerificationMode mode,
        bool walk,
        CancellationToken cancellation
    )
    {
        Launches.Add(launch);
        Observed.Add(launch.TargetAssemblyName);
        Observations.Add((concurrency, walk));
        Result<BaselineProfile, PipelineFailure> observed = OnObserve is { } behavior
            ? behavior(launch.TargetAssemblyName)
            : Result.Succeeded(Baseline);
        return Task.FromResult(observed);
    }

    /// <inheritdoc />
    public Task<NativeTestRun> RunSuiteAsync(
        WorkerLaunchPlan launch,
        double budgetMs,
        CancellationToken cancellation
    ) => throw new NotSupportedException();

    /// <inheritdoc />
    public Task<OrchestrationResult> ExecuteAsync(
        WorkerLaunchPlan launch,
        BaselineProfile baseline,
        IReadOnlyList<MutantPlan> plans,
        int concurrency,
        bool detectionMatrix,
        Action<RunProgress> progress,
        ExecutionControl control
    )
    {
        Launches.Add(launch);
        Executed.Add(plans);
        return Task.FromResult(
            OnControlled is { } controlled
                ? controlled(plans, control)
                : (OnExecute ?? Detecting)(plans)
        );
    }

    /// <inheritdoc />
    public TargetResult? TryRebuild(string snapshotPath, ReuseIdentity? identity, string targetName)
    {
        Consulted.Add(targetName);
        return OnRebuild(targetName);
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<MutantId, MutantVerdict> Inherit(InheritanceQuery query)
    {
        Inherited.Add(query);
        return OnInherit is { } behavior
            ? behavior(query.Mutants)
            : new Dictionary<MutantId, MutantVerdict>();
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<MutantId, string> PriorKillers(
        string snapshotPath,
        IReadOnlyList<Mutant> mutants
    )
    {
        PriorKillersRead++;
        return OnPriorKillers is { } behavior
            ? behavior(mutants)
            : new Dictionary<MutantId, string>();
    }

    /// <summary>書き出しを求められた確定結果と、報告内の相対 path の基準と、報告の置き場。呼び出しごとに一つ</summary>
    public List<(
        MutationRunResult Result,
        string ProjectRoot,
        string ReportsDirectory
    )> Written { get; } = [];

    /// <inheritdoc />
    public void Write(MutationRunResult result, string projectRoot, string reportsDirectory) =>
        Written.Add((result, projectRoot, reportsDirectory));

    /// <summary>計画した全変異を検出した実行の結果</summary>
    /// <param name="plans">実行する変異計画の列</param>
    /// <returns>計画の全変異の判定を持つ結果</returns>
    public static OrchestrationResult Detecting(IReadOnlyList<MutantPlan> plans) =>
        Verdicts(plans, _ => new MutantVerdict.Killed(TestName));

    /// <summary>計画ごとの判定を決めた実行の結果</summary>
    /// <param name="plans">実行する変異計画の列</param>
    /// <param name="verdict">計画から判定への対応</param>
    /// <returns>計画の全変異の判定を持つ結果</returns>
    public static OrchestrationResult Verdicts(
        IReadOnlyList<MutantPlan> plans,
        Func<MutantPlan, MutantVerdict> verdict
    ) =>
        new(
            plans.ToDictionary(plan => plan.MutantId, verdict),
            [],
            0,
            new Dictionary<MutantId, DetectionRow>()
        );

    /// <summary>準備に成功した対象一件。再利用の同一性は対象の名前から決まる値</summary>
    private Result<PreparedTarget, PipelineFailure> PreparedOf(
        TargetProjects request,
        string name
    ) =>
        Result.Succeeded<PreparedTarget>(
            new FakePreparedTarget(this, request, name)
            {
                TestRunner = Deployed,
                Subject = Subject,
                Inputs = Inputs,
            }
        );

    /// <summary>この検査環境の対象一件の変異生成</summary>
    /// <param name="Owner">検査環境</param>
    /// <param name="Request">対象の指定</param>
    /// <param name="TargetAssemblyName">対象の名前</param>
    private sealed record FakePreparedTarget(
        FakePipeline Owner,
        TargetProjects Request,
        string TargetAssemblyName
    )
        : PreparedTarget(
            Request,
            $"/work/{TargetAssemblyName}/{TargetAssemblyName}.Tests.dll",
            TargetAssemblyName,
            Owner.Identity
                ?? new ReuseIdentity(
                    $"closure:{TargetAssemblyName}",
                    $"fingerprint:{TargetAssemblyName}",
                    $"replay:{TargetAssemblyName}"
                ),
            null
        )
    {
        /// <inheritdoc />
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
            string mutatedDirectory,
            CancellationToken cancellation
        )
        {
            Owner.Generated.Add(TargetAssemblyName);
            Owner.OnGenerate();
            var assembly =
                Owner.Mutants.Count > 0
                    ? new MutatedAssembly(
                        Path.Combine(mutatedDirectory, TargetAssemblyName + ".dll"),
                        "address"
                    )
                    : null;
            return Task.FromResult<Result<MutatedArtifact, PipelineFailure>>(
                Result.Succeeded(
                    new MutatedArtifact(Owner.Mutants, Owner.CompileErrors, assembly, 0, 0)
                    {
                        SourceOnly = Owner.SourceOnly,
                        SchemataFailure = Owner.SchemataFailure,
                    }
                )
            );
        }
    }
}
