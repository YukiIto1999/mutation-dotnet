namespace Mutation.Domain;

/// <summary>
/// 実行全体の確定結果
/// 対象一件ごとの帰結の束
/// </summary>
/// <param name="Outcomes">対象ごとの帰結(入力に並べた順)</param>
/// <param name="Timings">実行全体の段階別所要時間</param>
public sealed record MutationRunResult(IReadOnlyList<TargetOutcome> Outcomes, PhaseTimings Timings)
{
    /// <summary>この走行の worker 証跡を指す報告からの相対 path</summary>
    public string? EvidencePath { get; init; }

    /// <summary>
    /// 判定に用いた実行方式
    /// review の選択結果は strict の全名簿の結果と区別
    /// </summary>
    public string? ExecutionPolicy { get; init; }

    /// <summary>変異の判定だけでなく各テストの成否を求めた走行かを示す値</summary>
    public bool DetectionMatrixRequested { get; init; }

    /// <summary>判定まで到達した対象の結果</summary>
    public IEnumerable<TargetResult> Completed =>
        Outcomes.OfType<TargetOutcome.Completed>().Select(outcome => outcome.Result);

    /// <summary>判定に至らなかった対象の失敗</summary>
    public IEnumerable<TargetOutcome.Failed> Failures => Outcomes.OfType<TargetOutcome.Failed>();

    /// <summary>取り消し以外の対象単位の失敗</summary>
    public IEnumerable<TargetOutcome.Failed> FailedTargets =>
        Failures.Where(failure => failure.Failure is not PipelineFailure.Interrupted);

    /// <summary>検出された変異の数(テスト失敗と時間超過の合計)</summary>
    public int DetectedCount => Completed.Sum(t => t.DetectedCount);

    /// <summary>検出されなかった変異の数(生存と被覆なしの合計)</summary>
    public int UndetectedCount => Completed.Sum(t => t.UndetectedCount);

    /// <summary>
    /// 変異検出率
    /// 母数は判定まで到達した対象だけ
    /// 検出も非検出もなければ不在
    /// </summary>
    public double? Score =>
        DetectedCount + UndetectedCount == 0
            ? null
            : (double)DetectedCount / (DetectedCount + UndetectedCount);

    /// <summary>
    /// 判定を確定できなかった変異の数
    /// 検出にも未検出にも数えない扱い
    /// </summary>
    public int UnjudgedCount => Completed.Sum(t => t.UnjudgedCount);

    /// <summary>束ねた判定が確定していても単独では判定が残る suite の列</summary>
    public IEnumerable<TargetResult> IncompleteSuites =>
        Completed.SelectMany(target => target.Suites).Where(suite => suite.UnjudgedCount > 0);

    /// <summary>要求した検出行列の証拠が欠けた対象(単独の suite も対象)</summary>
    public IEnumerable<TargetResult> IncompleteSuiteMatrices =>
        DetectionMatrixRequested
            ? Completed.Where(target => !SuiteTestEvidence.Complete(target))
            : [];

    /// <summary>未判定か suite の証拠の欠落がある走行</summary>
    public bool HasIncompleteResults =>
        UnjudgedCount > 0 || IncompleteSuites.Any() || IncompleteSuiteMatrices.Any();

    /// <summary>
    /// test runner の失敗で判定を確かめられなかった変異の数
    /// 検出にも未検出にも数えない扱い
    /// </summary>
    public int RunnerFailureCount => Completed.Sum(t => t.RunnerFailureCount);

    /// <summary>
    /// 取り消しを受けて止まった走行かを示す値
    /// 該当するのは判定に至らなかった対象がある走行か実行に至らなかった変異と実行の途中だった変異がある走行
    /// </summary>
    public bool IsInterrupted =>
        Failures.Any(failure => failure.Failure is PipelineFailure.Interrupted)
        || Completed.Any(t => t.IsInterrupted)
        || IncompleteSuites.Any(suite => suite.IsInterrupted);

    /// <summary>
    /// 全件の判定が確定した走行かを示す値
    /// 判定に至らなかった対象があれば変異の未判定がなくても未完了
    /// </summary>
    public bool IsComplete => !IsInterrupted && !FailedTargets.Any() && !HasIncompleteResults;

    /// <summary>
    /// 報告に残す走行の状態
    /// 取り消しで止まった interrupted
    /// 対象が失敗で判定に至らなかった failed
    /// 競合による遅れか test runner の失敗で判定できない変異が残った unjudged
    /// 全件が確定した completed
    /// </summary>
    public string State =>
        (IsInterrupted, FailedTargets.Any(), HasIncompleteResults) switch
        {
            (true, _, _) => "interrupted",
            (_, true, _) => "failed",
            (_, _, true) => "unjudged",
            _ => "completed",
        };

    /// <summary>対象ごとの所要時間と共有 build から実行全体の段階別所要時間を算出</summary>
    /// <param name="outcomes">対象ごとの帰結</param>
    /// <param name="buildMs">対象間で共有する build の所要時間</param>
    /// <param name="totalMs">全体の所要時間</param>
    /// <returns>段階ごとに合算した所要時間</returns>
    public static PhaseTimings Aggregate(
        IReadOnlyList<TargetOutcome> outcomes,
        double buildMs,
        double totalMs
    )
    {
        var completed = outcomes
            .OfType<TargetOutcome.Completed>()
            .Select(outcome => outcome.Result)
            .ToArray();
        return new PhaseTimings(
            buildMs,
            completed.Sum(t => t.Timings.MutateMs),
            completed.Sum(t => t.Timings.CompileMs),
            completed.Sum(t => t.Timings.BaselineMs),
            completed.Sum(t => t.Timings.TestingMs),
            totalMs
        );
    }
}
