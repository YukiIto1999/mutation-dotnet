using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>報告と差分の port を決めた結果に固定した、変わった行の判定の use-case の組み立て</summary>
internal static class ChangedLinesJudgeScene
{
    /// <summary>10 行目だけが変わった差分と、指定の変異を持つ報告からの判定の組み立て</summary>
    internal static JudgeChangedLines JudgeWith(params RecordedMutant[] mutants) =>
        JudgeReport(new RecordedReport("/repo", mutants));

    /// <summary>10 行目だけが変わった差分と、指定の変異と未分析の影響の関係を持つ報告からの判定の組み立て</summary>
    internal static JudgeChangedLines JudgeWithUnanalysed(
        IReadOnlyList<string>? unanalysed,
        params RecordedMutant[] mutants
    ) => JudgeReport(new RecordedReport("/repo", mutants, unanalysed));

    /// <summary>10 行目だけが変わった差分と、指定の変異と走行の記録を持つ報告からの判定の組み立て</summary>
    internal static JudgeChangedLines JudgeWithRun(
        RecordedRun? run,
        params RecordedMutant[] mutants
    ) => JudgeReport(new RecordedReport("/repo", mutants, null, run));

    /// <summary>10 行目だけが変わった差分と、指定の報告からの判定の組み立て</summary>
    private static JudgeChangedLines JudgeReport(RecordedReport report) =>
        new(
            new FakeReports(Result.Succeeded(report)),
            new FakeChangedLines(
                Result.Succeeded(
                    new ChangedLines(
                        new Dictionary<string, IReadOnlyList<LineRange>>(StringComparer.Ordinal)
                        {
                            [Path.GetFullPath("/repo/A.cs")] = [new LineRange(10, 10)],
                        }
                    )
                )
            )
        );

    /// <summary>決めた読み込み結果を返す報告の port</summary>
    internal sealed class FakeReports(Result<RecordedReport, PipelineFailure> result)
        : IRecordedReports
    {
        /// <inheritdoc />
        public Result<RecordedReport, PipelineFailure> Read(string reportPath) => result;
    }

    /// <summary>決めた解決結果を返し、受けた要求を記録する差分の port</summary>
    internal sealed class FakeChangedLines(Result<ChangedLines, PipelineFailure> result)
        : IChangedLines
    {
        /// <summary>受けた directory と基点の列</summary>
        public List<(string Directory, string SinceRef)> Requests { get; } = [];

        /// <inheritdoc />
        public Result<ChangedLines, PipelineFailure> Resolve(string directory, string sinceRef)
        {
            Requests.Add((directory, sinceRef));
            return result;
        }
    }
}
