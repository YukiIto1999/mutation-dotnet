using System.Globalization;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reports;

/// <summary>走行が全件の判定を確定したかの、二つの報告への記述</summary>
internal static class RunStateReport
{
    /// <summary>runner の失敗の理由を報告へ残す長さの上限</summary>
    private const int MaxDetailLength = 200;

    /// <summary>走行の状態と、判定を確定できなかった変異の内訳の記述</summary>
    /// <param name="result">実行全体の確定結果</param>
    /// <returns>mutation-report.json と timings.json の run の欄</returns>
    public static object Describe(MutationRunResult result)
    {
        var causes = result.Completed.SelectMany(t => t.Verdicts.Values).OfType<MutantVerdict.Unjudged>().Select(v => v.Cause).ToArray();
        return new
        {
            scorePolicyVersion = 2,
            executionPolicy = result.ExecutionPolicy,
            detectionMatrixRequested = result.DetectionMatrixRequested,
            evidencePath = result.EvidencePath,
            failureReasons = result.FailedTargets.ToDictionary(failure => failure.Name, failure => failure.Failure switch
            {
                PipelineFailure.WorkerFailed worker => Summary(worker.Reason),
                PipelineFailure.NativeBaselineFailed native => Summary(native.Reason),
                _ => failure.Failure.GetType().Name,
            }),
            state = result.State,
            complete = result.IsComplete,
            unjudged = causes.Length,
            unjudgedBy = new
            {
                notRun = causes.OfType<UnjudgedCause.NotRun>().Count(),
                interrupted = causes.OfType<UnjudgedCause.Interrupted>().Count(),
                contendedTimeout = causes.OfType<UnjudgedCause.ContendedTimeout>().Count(),
                runnerFailure = causes.OfType<UnjudgedCause.RunnerFailure>().Count(),
                suitesIncomplete = causes.OfType<UnjudgedCause.SuitesIncomplete>().Count(),
                unstable = causes.OfType<UnjudgedCause.Unstable>().Count(),
            },
            interruptedTargets = result
                .Failures.Where(failure => failure.Failure is PipelineFailure.Interrupted)
                .Select(failure => failure.Name)
                .ToArray(),
            failedTargets = result.FailedTargets.Select(failure => failure.Name).ToArray(),
            suiteGroups = result.Completed.Where(target => target.Suites.Count > 0)
                .Select(target => new { target = target.Name, members = target.Suites.Select(suite => suite.Name).ToArray() })
                .ToArray(),
            incompleteSuites = result.IncompleteSuites.Select(suite => suite.Name).ToArray(),
            incompleteSuiteMatrices = result.IncompleteSuiteMatrices.Select(target => target.Name).ToArray(),
            unbuiltTargets = result.Completed.Where(target => target.Unbuilt is not null)
                .Select(target => new { target = target.Name, reason = target.Unbuilt!.Name })
                .ToArray(),
            selection = result
                .Completed.SelectMany(target => target.Suites.Count > 0 ? target.Suites : [target])
                .Where(target => target.Selection is not null)
                .Select(target => Selection(target.Name, target.Selection!))
                .ToArray(),
        };
    }

    /// <summary>`--since` の実行で、対象の変異候補を選んだ範囲と理由と未分析の関係の記述</summary>
    private static object Selection(string target, CandidateSelection selection) =>
        new
        {
            target,
            scope = selection.Scope.Name,
            reasons = Reasons(selection.Reasons),
            unanalysed = Reasons(selection.Unanalysed),
        };

    /// <summary>変更した file が対象へ届く関係と file の記述</summary>
    private static object[] Reasons(IReadOnlyList<ImpactReason> reasons) =>
        [.. reasons.Select(reason => new { relation = reason.Relation.Name, paths = reason.Paths })];

    /// <summary>判定を確定できなかった理由の、報告の statusReason への記述</summary>
    /// <param name="cause">確定できなかった理由</param>
    /// <returns>変異の statusReason に書く英文</returns>
    public static string Reason(UnjudgedCause cause) =>
        cause switch
        {
            UnjudgedCause.NotRun => "Unjudged: the run stopped before this mutant was tested",
            UnjudgedCause.Interrupted => "Unjudged: the run stopped while this mutant was being tested",
            UnjudgedCause.ContendedTimeout contended => string.Create(
                CultureInfo.InvariantCulture,
                $"Unjudged: the tests timed out while the machine was too slow to trust the timeout ({Control(contended)} against a {contended.BudgetMs:F0} ms budget)"
            ),
            UnjudgedCause.RunnerFailure failure =>
                $"Unjudged: the test runner failed, so no test result exists for this mutant; it is not counted as detected ({Summary(failure.Detail)})",
            UnjudgedCause.SuitesIncomplete incomplete =>
                $"Unjudged: no test suite detected this mutant and these suites did not judge it: {string.Join(", ", incomplete.Suites)}",
            UnjudgedCause.Unstable unstable =>
                $"Unjudged: the verdict was not reproducible; it was {unstable.First}, then {unstable.Second} when rechecked in a fresh process with the roster reversed",
        };

    /// <summary>worker か native runner の失敗の理由の、報告に残す先頭一行への切り詰め。stack trace 全体を変異ごとに書かない</summary>
    private static string Summary(string detail)
    {
        var firstLine = detail.Trim().Split('\n', 2)[0].TrimEnd('\r');
        return firstLine.Length <= MaxDetailLength ? firstLine : string.Concat(firstLine.AsSpan(0, MaxDetailLength), "...");
    }

    /// <summary>対照の実行の結果の記述</summary>
    private static string Control(UnjudgedCause.ContendedTimeout contended) =>
        contended.ControlMs is { } ms
            ? string.Create(CultureInfo.InvariantCulture, $"an unmutated control run took {ms:F0} ms")
            : "an unmutated control run did not finish";
}
