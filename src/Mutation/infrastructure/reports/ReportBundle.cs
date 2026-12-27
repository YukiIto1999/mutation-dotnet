using Mutation.Domain;

namespace Mutation.Infrastructure.Reports;

/// <summary>一回の実行が残す全ての報告の一括書き出し</summary>
public static class ReportBundle
{
    /// <summary>互換レポートと SARIF と実測の一括の書き出し</summary>
    /// <remarks>
    /// 同じ対象を複数のテスト suite で検査した結果は本報告に束ねた判定を記録
    /// 束ねる前の判定と検出行列と実測は suite 接頭語付きの報告に記録
    /// </remarks>
    /// <param name="result">実行全体の確定結果</param>
    /// <param name="projectRoot">互換レポート内の相対 path の基準</param>
    /// <param name="reportsDirectory">報告を置く directory</param>
    public static void Write(MutationRunResult result, string projectRoot, string reportsDirectory)
    {
        Directory.CreateDirectory(reportsDirectory);
        StrykerReport.Write(
            result,
            projectRoot,
            Path.Combine(reportsDirectory, "mutation-report.json")
        );
        SarifReport.Write(
            result,
            projectRoot,
            Path.Combine(reportsDirectory, "mutation-report.sarif")
        );
        TimingsReport.Write(result, Path.Combine(reportsDirectory, "timings.json"));
        var suiteReport = Path.Combine(reportsDirectory, "suite-mutation-report.json");
        var suiteTimings = Path.Combine(reportsDirectory, "suite-timings.json");
        if (!result.Completed.Any(target => target.Suites.Count > 0))
        {
            File.Delete(suiteReport);
            File.Delete(suiteTimings);
            return;
        }

        var separate = result with { Outcomes = [.. result.Outcomes.SelectMany(Separate)] };
        StrykerReport.Write(separate, projectRoot, suiteReport);
        TimingsReport.Write(separate, suiteTimings);
    }

    /// <summary>束ねた結果の suite ごとの帰結への展開</summary>
    private static IEnumerable<TargetOutcome> Separate(TargetOutcome outcome) =>
        outcome is TargetOutcome.Completed { Result.Suites.Count: > 0 } combined
            ? combined.Result.Suites.Select(suite => new TargetOutcome.Completed(suite))
            : [outcome];
}
