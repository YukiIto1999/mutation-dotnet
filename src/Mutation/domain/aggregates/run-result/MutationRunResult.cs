
namespace Mutation.Domain;

/// <summary>実行全体の確定結果。対象一件ごとの帰結の束</summary>
/// <param name="Outcomes">対象ごとの帰結。入力に並べた順</param>
/// <param name="Timings">実行全体の段階別所要時間</param>
public sealed record MutationRunResult(IReadOnlyList<TargetOutcome> Outcomes, PhaseTimings Timings)
{
    /// <summary>この走行の worker 証跡を指す報告からの相対 path</summary>
    public string? EvidencePath { get; init; }

    /// <summary>判定に用いた実行方式。review の選択結果は strict の全名簿の結果と区別する</summary>
    public string? ExecutionPolicy { get; init; }

    /// <summary>変異の判定だけでなく、各テストの成否を求めた走行</summary>
    public bool DetectionMatrixRequested { get; init; }

    /// <summary>判定まで到達した対象の結果</summary>
    public IEnumerable<TargetResult> Completed =>
        Outcomes.OfType<TargetOutcome.Completed>().Select(outcome => outcome.Result);

    /// <summary>対象単位の検査の失敗</summary>
    /// <remarks>単体検査の判定が残る対象でも基準実行の失敗は対象単位の失敗</remarks>
    public IEnumerable<TargetOutcome.Failed> Failures
    {
        get
        {
            foreach (var outcome in Outcomes)
            {
                if (outcome is TargetOutcome.Failed failed)
                {
                    yield return failed;
                }
                else if (outcome is TargetOutcome.Completed completed)
                {
                    if (BaselineFailureOf(completed.Result) is { } baseline)
                    {
                        yield return baseline;
                    }
                    foreach (var suiteBaseline in completed.Result.Suites.Select(BaselineFailureOf).OfType<TargetOutcome.Failed>())
                    {
                        yield return suiteBaseline;
                    }
                }
            }
        }
    }

    /// <summary>単体経路の判定を残した対象で起きた基準実行の失敗</summary>
    /// <param name="target">対象固有の判定と基準実行の結果</param>
    /// <returns>基準実行の失敗の帰結</returns>
    private static TargetOutcome.Failed? BaselineFailureOf(TargetResult target) =>
        target.BaselineFailure is { } failure ? new TargetOutcome.Failed(target.Name, failure, target.Timings.BaselineMs) : null;

    /// <summary>取り消し以外の対象単位の失敗</summary>
    public IEnumerable<TargetOutcome.Failed> FailedTargets =>
        Failures.Where(failure => failure.Failure is not PipelineFailure.Interrupted);

    /// <summary>検出された変異の数。テスト失敗と時間超過の合計</summary>
    public int DetectedCount => Completed.Sum(t => t.DetectedCount);

    /// <summary>検出されなかった変異の数。生存と被覆なしの合計</summary>
    public int UndetectedCount => Completed.Sum(t => t.UndetectedCount);

    /// <summary>変異検出率。判定まで到達した対象だけを母数にする。検出も非検出もなければ不在</summary>
    public double? Score =>
        DetectedCount + UndetectedCount == 0
            ? null
            : (double)DetectedCount / (DetectedCount + UndetectedCount);

    /// <summary>判定を確定できなかった変異の数。検出にも未検出にも数えない</summary>
    public int UnjudgedCount => Completed.Sum(t => t.UnjudgedCount);

    /// <summary>束ねた判定が確定していても単独では判定が残る suite の列</summary>
    public IEnumerable<TargetResult> IncompleteSuites =>
        Completed.SelectMany(target => target.Suites).Where(suite => suite.UnjudgedCount > 0);

    /// <summary>要求した検出行列の証拠が欠けた対象。単独の suite も含む</summary>
    public IEnumerable<TargetResult> IncompleteSuiteMatrices =>
        DetectionMatrixRequested ? Completed.Where(target => !SuiteTestEvidence.Complete(target)) : [];

    /// <summary>未判定か suite の証拠の欠落がある走行</summary>
    public bool HasIncompleteResults => UnjudgedCount > 0 || IncompleteSuites.Any() || IncompleteSuiteMatrices.Any();

    /// <summary>test runner の失敗で判定を確かめられなかった変異の数。検出にも未検出にも数えない</summary>
    public int RunnerFailureCount => Completed.Sum(t => t.RunnerFailureCount);

    /// <summary>取り消しを受けて止まった走行か。判定に至らなかった対象か、実行に至らなかった変異と実行の途中だった変異がある</summary>
    public bool IsInterrupted =>
        Failures.Any(failure => failure.Failure is PipelineFailure.Interrupted)
        || Completed.Any(t => t.IsInterrupted)
        || IncompleteSuites.Any(suite => suite.IsInterrupted);

    /// <summary>全件の判定が確定した走行か。判定に至らなかった対象があれば、変異の未判定がなくても完了としない</summary>
    public bool IsComplete => !IsInterrupted && !FailedTargets.Any() && !HasIncompleteResults;

    /// <summary>報告に残す走行の状態。取り消しで止まった interrupted、対象が失敗で判定に至らなかった failed、競合による遅れか test runner の失敗で判定できない変異が残った unjudged、全件が確定した completed</summary>
    public string State =>
        (IsInterrupted, FailedTargets.Any(), HasIncompleteResults) switch
        {
            (true, _, _) => "interrupted",
            (_, true, _) => "failed",
            (_, _, true) => "unjudged",
            _ => "completed",
        };

    /// <summary>対象ごとの所要時間と共有 build からの、実行全体の段階別所要時間の算出</summary>
    /// <param name="outcomes">対象ごとの帰結</param>
    /// <param name="buildMs">対象間で共有する build の所要時間</param>
    /// <param name="totalMs">全体の所要時間</param>
    /// <returns>段階ごとに合算した所要時間</returns>
    public static PhaseTimings Aggregate(IReadOnlyList<TargetOutcome> outcomes, double buildMs, double totalMs)
    {
        var completed = outcomes.OfType<TargetOutcome.Completed>().Select(outcome => outcome.Result).ToArray();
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
