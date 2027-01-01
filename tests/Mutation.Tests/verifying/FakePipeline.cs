using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>変異検査の workflow を port の代役だけで通す検査環境</summary>
/// <remarks>
/// 資源に触れない代役なので取り消しや失敗を段階の途中に差し込める構成
/// 対象ごとの準備・継承の照合・生成・基準実行・変異の実行・判定の追記が何に何回呼ばれたかの記録
/// 既定の応答は名簿の先頭のテストが全変異を被覆し実行した変異を全て検出するもの
/// </remarks>
internal sealed partial class FakePipeline
    : IMutantSource,
        IWorkerRuns,
        ISnapshots,
        IVerificationReports
{
    /// <summary>名簿の先頭のテストの表示名</summary>
    public const string TestName = "Calc.Add";

    /// <summary>対象 project の名前の列(並べた順に検査)</summary>
    private readonly string[] names;

    /// <summary>既定の基準実行の観測(変異の一覧が決まってからの組み立て)</summary>
    private BaselineProfile? baseline;

    /// <summary>対象 project の名前を決めた検査環境</summary>
    /// <param name="names">対象 project の名前の列</param>
    public FakePipeline(params string[] names) => this.names = names;

    /// <summary>
    /// 変異 assembly に織り込む変異の一覧(対象ごとに用意)
    /// 一覧が空なら変異 assembly の作成なし
    /// 連番 0 の一件だけが既定
    /// </summary>
    public IReadOnlyList<Mutant> Mutants { get; init; } = [MutantOf(0)];

    /// <summary>変異 assembly に織り込めない単体ソースの候補(<see cref="Engine"/> で判定)</summary>
    public IReadOnlyList<Mutant> SourceOnly { get; init; } = [];

    /// <summary>単体ソースの候補を判定する基準経路(既定なし)</summary>
    public ReplayReference? Engine { get; init; }

    /// <summary>前回の保存と追記の読み書き(既定はこの環境の代役)</summary>
    public ISnapshots? Snapshots { get; init; }

    /// <summary>走行の出力先(相対 path の基準も兼用)</summary>
    public string OutputDirectory { get; init; } = "/out";

    /// <summary>全対象の再利用の同一性(不在なら対象の名前から決まる値)</summary>
    public ReuseIdentity? Identity { get; init; }

    /// <summary>schemata を組めなかった理由(不在なら生成時の組み立てに成功)</summary>
    public string? SchemataFailure { get; init; }

    /// <summary>変異の生成の間に起きること(既定は何も起きない設定)</summary>
    public Action OnGenerate { get; init; } = () => { };

    /// <summary>全対象の準備が持つ対象の compile(不在なら compile が分からない対象)</summary>
    public CscInvocation? Subject { get; init; }

    /// <summary>配備済みのテスト実行体の種類(既定は分からない対象)</summary>
    public NativeRunner? Deployed { get; init; }

    /// <summary>全対象の準備が持つ入力の見張り(既定は置き換わらない入力)</summary>
    public IInputWatch Inputs { get; init; } = UnwatchedInputs.Instance;

    /// <summary>rollback で無効化された変異の連番</summary>
    public IReadOnlySet<MutantId> CompileErrors { get; init; } = new HashSet<MutantId>();

    /// <summary>
    /// 基準実行の観測
    /// 既定は全変異を名簿の先頭のテストが被覆する観測
    /// </summary>
    public BaselineProfile Baseline
    {
        get => baseline ??= ProfileOf(Mutants);
        init => baseline = value;
    }

    /// <summary>被覆を推定で使い保存を読める review の制御(一本の lane で再検証なし)</summary>
    public static ExecutionSettings Review { get; } =
        new(1, false, false, false, VerificationMode.Review);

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

    /// <summary>変異一式の提供と報告の書き出しを差し替え他の port にはこの環境を使った workflow</summary>
    /// <param name="source">変異一式の提供</param>
    /// <param name="written">報告の書き出し(不在ならこの環境)</param>
    /// <returns>差し替えた port を使う workflow</returns>
    public RunMutationTesting WorkflowOf(
        IMutantSource source,
        IVerificationReports? written = null
    ) => new(source, this, Snapshots ?? this, written ?? this, Engine);

    /// <summary>判定まで進む一対象の走行で得る対象の確定結果</summary>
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

    /// <summary>一つのソースの変異(違いは連番だけ)</summary>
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

    /// <summary>前回の保存から再構築された体の確定結果(全変異を検出)</summary>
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

    /// <summary>
    /// この環境の対象を検査する要求
    /// 同一性へ畳む設定は継承を使うかによらず要求に添えるもの
    /// </summary>
    /// <param name="withBaseline">前回実行の保存から判定を継承するか</param>
    /// <param name="execution">実行と判定の制御(既定は一本の lane で再検証なし)</param>
    /// <returns>変異対象を絞らない一回の検査の入力</returns>
    public RunRequest Request(bool withBaseline = false, ExecutionSettings? execution = null) =>
        new(
            TargetRequests(),
            new MutationSelection([], null, false, [], []),
            execution ?? new ExecutionSettings(1, false, false, false),
            OutputDirectory,
            withBaseline
        );

    /// <summary>書き出しを求められた確定結果と報告内の相対 path の基準と報告の置き場(呼び出しごとに一つ)</summary>
    public List<(
        MutationRunResult Result,
        string ProjectRoot,
        string ReportsDirectory
    )> Written { get; } = [];

    /// <inheritdoc />
    public void Write(MutationRunResult result, string projectRoot, string reportsDirectory) =>
        Written.Add((result, projectRoot, reportsDirectory));
}
