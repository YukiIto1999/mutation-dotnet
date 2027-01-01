namespace Mutation.Domain;

/// <summary>対象一件の確定結果</summary>
/// <param name="Name">対象 project の名前</param>
/// <param name="Mutants">検査対象となった全変異</param>
/// <param name="Verdicts">変異の連番から確定結果への対応</param>
/// <param name="Tests">初回実行で観測したテストの素性</param>
/// <param name="Timings">段階別の所要時間</param>
/// <param name="MutantTimings">変異ごとの所要時間の記録</param>
/// <param name="WorkerRestarts">時間切れなどで worker を作り直した回数</param>
/// <param name="Detections">検出行列を求めた実行での変異の連番から検出行列の行への対応</param>
/// <param name="Selection">`--since` の実行で変異候補をどの範囲に選んだかの記録(差分運用でなければ不在)</param>
public sealed record TargetResult(
    string Name,
    IReadOnlyList<Mutant> Mutants,
    IReadOnlyDictionary<MutantId, MutantVerdict> Verdicts,
    IReadOnlyList<TestCaseInfo> Tests,
    TargetTimings Timings,
    IReadOnlyList<MutantTiming> MutantTimings,
    int WorkerRestarts,
    IReadOnlyDictionary<MutantId, DetectionRow> Detections,
    CandidateSelection? Selection = null
)
{
    /// <summary>不活性な基準実行で変異を通過したテストの観測</summary>
    public CoverageMap? Coverage { get; init; }

    /// <summary>
    /// 変異を生成した対象の compile の記録
    /// 別の compile の変異は集約の対象外
    /// </summary>
    public CscInvocation? Subject { get; init; }

    /// <summary>build の前に変異を一件も作らないと決まり build しなかった理由(build した対象では不在)</summary>
    public UnbuiltReason? Unbuilt { get; init; }

    /// <summary>
    /// 変異を一件も持たない理由(変異があれば不在)
    /// 束ねた suite は一つの走行の選択を共有するので先頭の suite の理由
    /// </summary>
    public EmptyReason? Empty
    {
        get
        {
            if (Mutants.Count > 0)
            {
                return null;
            }
            if (Suites.Count > 0)
            {
                return Suites[0].Empty;
            }
            if (Unbuilt is { } unbuilt)
            {
                return new EmptyReason.NotBuilt(unbuilt);
            }
            return Selection?.Scope switch
            {
                SelectionScope.NoImpact => new EmptyReason.NoImpact(),
                SelectionScope.ExplicitSubset => new EmptyReason.NoMutantOnChangedLines(),
                SelectionScope.FullProduction or null => new EmptyReason.NoMutableCode(),
            };
        }
    }

    /// <summary>同じ対象の compile を検査した suite ごとの判定(単独の結果では空)</summary>
    public IReadOnlyList<TargetResult> Suites { get; init; } = [];

    /// <summary>
    /// 単体ソースの native 実行で検査した変異
    /// schemata の被覆はこの集合に帰属しない扱い
    /// </summary>
    public IReadOnlySet<MutantId>? SourceMutantIds { get; init; }

    /// <summary>単体ソースの候補のうち対象を compile した build の csc と同じ compiler の検査器が compile の失敗を確定した変異</summary>
    public IReadOnlySet<MutantId>? ProbeMutantIds { get; init; }

    /// <summary>
    /// 単体ソースの候補のうち compile の検査器が判定できなかった変異とその理由
    /// 通常の SDK の build による判定
    /// </summary>
    public IReadOnlyDictionary<MutantId, string>? ProbeUnavailable { get; init; }

    /// <summary>判定を前回の保存から継承しこの走行では実行していない変異</summary>
    public IReadOnlySet<MutantId>? InheritedMutantIds { get; init; }

    /// <summary>この走行で実際に得た単体観測の報告 directory からの相対 path</summary>
    public IReadOnlyDictionary<MutantId, string>? SourceEvidence { get; init; }

    /// <summary>検出された変異の数(テスト失敗と時間超過の合計)</summary>
    public int DetectedCount =>
        Verdicts.Values.Count(v => v is MutantVerdict.Killed or MutantVerdict.TimedOut);

    /// <summary>検出されなかった変異の数(生存と被覆なしの合計)</summary>
    public int UndetectedCount => Verdicts.Values.Count(v => v.IsUndetected);

    /// <summary>
    /// 判定を確定できなかった変異の数
    /// 検出にも未検出にも数えない扱い
    /// </summary>
    public int UnjudgedCount => Verdicts.Values.Count(v => v is MutantVerdict.Unjudged);

    /// <summary>
    /// test runner の失敗で判定を確かめられなかった変異の数
    /// 検出にも未検出にも数えない扱い
    /// </summary>
    public int RunnerFailureCount =>
        Verdicts.Values.Count(v =>
            v is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure }
        );

    /// <summary>走行が止まって実行に至らなかったか実行の途中だった変異の有無</summary>
    public bool IsInterrupted =>
        Verdicts.Values.Any(v =>
            v is MutantVerdict.Unjudged { Cause: UnjudgedCause.NotRun or UnjudgedCause.Interrupted }
        );
}
