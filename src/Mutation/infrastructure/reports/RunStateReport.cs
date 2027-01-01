using System.Globalization;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reports;

/// <summary>走行が全件の判定を確定したかどうかを二つの報告に記述するクラス</summary>
internal static class RunStateReport
{
    /// <summary>runner の失敗の理由を報告へ残す長さの上限</summary>
    private const int MaxDetailLength = 200;

    /// <summary>置き換わった入力の path を一件の理由に並べる件数の上限</summary>
    private const int MaxListedPaths = 3;

    /// <summary>
    /// 走行の状態と変異の内訳の記述
    /// 内訳の対象は判定を確定できなかった変異
    /// </summary>
    /// <param name="result">実行全体の確定結果</param>
    /// <returns>mutation-report.json と timings.json の run の欄</returns>
    public static object Describe(MutationRunResult result)
    {
        var causes = result
            .Completed.SelectMany(t => t.Verdicts.Values)
            .OfType<MutantVerdict.Unjudged>()
            .Select(v => v.Cause)
            .ToArray();
        return new
        {
            scorePolicyVersion = 2,
            executionPolicy = result.ExecutionPolicy,
            detectionMatrixRequested = result.DetectionMatrixRequested,
            evidencePath = result.EvidencePath,
            failureReasons = result.FailedTargets.ToDictionary(
                failure => failure.Name,
                failure => Reason(failure.Failure)
            ),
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
                inputsChanged = causes.OfType<UnjudgedCause.InputsChanged>().Count(),
            },
            interruptedTargets = result
                .Failures.Where(failure => failure.Failure is PipelineFailure.Interrupted)
                .Select(failure => failure.Name)
                .ToArray(),
            failedTargets = result.FailedTargets.Select(failure => failure.Name).ToArray(),
            suiteGroups = result
                .Completed.Where(target => target.Suites.Count > 0)
                .Select(target => new
                {
                    target = target.Name,
                    members = target.Suites.Select(suite => suite.Name).ToArray(),
                })
                .ToArray(),
            incompleteSuites = result.IncompleteSuites.Select(suite => suite.Name).ToArray(),
            incompleteSuiteMatrices = result
                .IncompleteSuiteMatrices.Select(target => target.Name)
                .ToArray(),
            emptyTargets = result
                .Completed.Where(target => target.Empty is not null)
                .Select(target => new
                {
                    target = target.Name,
                    reason = target.Empty!.Name,
                    built = target.Unbuilt is null,
                })
                .ToArray(),
            selection = result
                .Completed.SelectMany(target => target.Suites.Count > 0 ? target.Suites : [target])
                .Where(target => target.Selection is not null)
                .Select(target => Selection(target.Name, target.Selection!))
                .ToArray(),
        };
    }

    /// <summary>`--since` の実行で対象の変異候補を選んだ範囲と理由と未分析の関係の記述</summary>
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
        [
            .. reasons.Select(reason => new
            {
                relation = reason.Relation.Name,
                paths = reason.Paths,
            }),
        ];

    /// <summary>対象が判定に至らなかった理由の記述(種類の名前と詳細)</summary>
    /// <param name="failure">対象を中断した失敗</param>
    /// <returns>
    /// failureReasons に書く文
    /// 種類の名前は timings.json の対象の reason と同じ名前
    /// </returns>
    private static string Reason(PipelineFailure failure)
    {
        var detail = failure switch
        {
            PipelineFailure.SolutionUnresolved solution =>
                $"{solution.SolutionPath}: {solution.Reason}",
            PipelineFailure.ProjectUnevaluated project =>
                $"{project.ProjectPath}: {project.Detail}",
            PipelineFailure.BuildFailed failed => failed.Detail,
            PipelineFailure.BuildRecordUnreadable unreadable =>
                $"{unreadable.BinlogPath}: {unreadable.Reason}",
            PipelineFailure.CompilerArgumentsNotFound notFound => notFound.ProjectPath,
            PipelineFailure.TargetFrameworkUnresolved framework =>
                $"{framework.TestProjectPath} (requested: {framework.Requested ?? "none"}; available: {string.Join(", ", framework.Built)})",
            PipelineFailure.CompilationUnresolved compilation =>
                $"{compilation.ProjectPath}: {compilation.Reason}",
            PipelineFailure.TargetsConflict conflict => conflict.Reason,
            PipelineFailure.CompileFailed compile => compile.Diagnostics,
            PipelineFailure.WorkerFailed worker => worker.Reason,
            PipelineFailure.NativeBaselineFailed native => native.Reason,
            PipelineFailure.SinceUnavailable since => since.Reason,
            PipelineFailure.NoTestsFound noTests => noTests.TestAssembly,
            PipelineFailure.InputsChanged changed => Listed(changed.Paths),
            PipelineFailure.OutputUnavailable output => $"{output.Directory}: {output.Reason}",
            PipelineFailure.ContinuationUnavailable continuation => continuation.Reason,
            PipelineFailure.ReportUnreadable report => $"{report.ReportPath}: {report.Reason}",
            PipelineFailure.ReportOfFailedRun report => report.ReportPath,
            PipelineFailure.ReportOfInterruptedRun report => report.ReportPath,
            PipelineFailure.UnjudgedOnChangedLines unjudged => string.Create(
                CultureInfo.InvariantCulture,
                $"{unjudged.Count} mutants"
            ),
            PipelineFailure.Interrupted => "",
        };
        return detail.Trim() is { Length: > 0 } text
            ? $"{failure.GetType().Name}: {text}"
            : failure.GetType().Name;
    }

    /// <summary>判定を確定できなかった理由を報告の statusReason に記述する処理</summary>
    /// <param name="cause">確定できなかった理由</param>
    /// <returns>変異の statusReason に書く英文</returns>
    public static string Reason(UnjudgedCause cause) =>
        cause switch
        {
            UnjudgedCause.NotRun => "Unjudged: the run stopped before this mutant was tested",
            UnjudgedCause.Interrupted =>
                "Unjudged: the run stopped while this mutant was being tested",
            UnjudgedCause.ContendedTimeout contended => string.Create(
                CultureInfo.InvariantCulture,
                $"Unjudged: the tests timed out while the machine was too slow to trust the timeout (an unmutated control run did not finish within {contended.LimitMs:F0} ms)"
            ),
            UnjudgedCause.RunnerFailure failure =>
                $"Unjudged: the test runner failed, so no test result exists for this mutant; it is not counted as detected ({Summary(failure.Detail)})",
            UnjudgedCause.SuitesIncomplete incomplete =>
                $"Unjudged: no test suite detected this mutant and these suites did not judge it: {string.Join(", ", incomplete.Suites)}",
            UnjudgedCause.Unstable unstable =>
                $"Unjudged: the verdict was not reproducible; it was {unstable.First}, then {unstable.Second} when rechecked in a fresh process with the roster reversed",
            UnjudgedCause.InputsChanged changed =>
                $"Unjudged: these inputs were replaced while the run was judging, so the result would not describe the version the run started from: {Listed(changed.Paths)}",
        };

    /// <summary>file の列の記述(先頭の数件と残りの件数)</summary>
    private static string Listed(IReadOnlyList<string> paths) =>
        paths.Count <= MaxListedPaths
            ? string.Join(", ", paths)
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{string.Join(", ", paths.Take(MaxListedPaths))} and {paths.Count - MaxListedPaths} more"
            );

    /// <summary>
    /// runner の失敗の理由を変異ごとに残す先頭一行に切り詰める処理
    /// 全文を対象ごとの failureReasons に書くのは一度だけ
    /// </summary>
    private static string Summary(string detail)
    {
        var firstLine = detail.Trim().Split('\n', 2)[0].TrimEnd('\r');
        return firstLine.Length <= MaxDetailLength
            ? firstLine
            : string.Concat(firstLine.AsSpan(0, MaxDetailLength), "...");
    }
}
