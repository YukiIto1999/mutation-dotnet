using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;

namespace Mutation.Tests;

/// <summary>走行の結果から書き出した報告一式の読み戻し</summary>
internal static class WrittenReports
{
    /// <summary>まだ無い directory へ書き出した報告の file 名ごとの中身</summary>
    /// <param name="results">同じ directory へ順に書き出す走行の結果</param>
    /// <returns>最後の書き出しの後に directory にある file の名前と JSON</returns>
    public static IReadOnlyDictionary<string, JsonElement> Of(params MutationRunResult[] results)
    {
        var parent = Directory.CreateTempSubdirectory("mutation-reports-");
        try
        {
            var reports = Path.Combine(parent.FullName, "reports");
            foreach (var result in results)
            {
                ReportBundle.Write(result, "/repo", reports);
            }

            return Directory
                .EnumerateFiles(reports)
                .ToDictionary(
                    file => Path.GetFileName(file),
                    file => JsonElement.Parse(File.ReadAllText(file))
                );
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }

    /// <summary>判定まで到達した対象だけの走行について互換レポートに載る変異の列</summary>
    /// <param name="target">`/repo/src/A.cs` の変異を持つ対象</param>
    /// <param name="policy">走行の判定方針</param>
    /// <returns>報告に書かれた順の変異</returns>
    public static JsonElement[] Mutants(TargetResult target, string? policy = null) =>
        [
            .. Of(Run(target) with { ExecutionPolicy = policy })["mutation-report.json"]
                .GetProperty("files")
                .GetProperty("src/A.cs")
                .GetProperty("mutants")
                .EnumerateArray(),
        ];

    /// <summary>判定まで到達した対象だけの走行の結果</summary>
    /// <param name="targets">対象の確定結果</param>
    /// <returns>実測が零の走行の結果</returns>
    public static MutationRunResult Run(params TargetResult[] targets) =>
        new(
            [.. targets.Select(target => new TargetOutcome.Completed(target))],
            new PhaseTimings(0, 0, 0, 0, 0, 0)
        );

    /// <summary>`/repo/src/A.cs` の変異が連番順に指定の判定を持つ対象の確定結果</summary>
    /// <param name="name">対象の名前</param>
    /// <param name="verdicts">連番順の判定</param>
    /// <returns>テスト `Calc.Add` と `Calc.Sub` を名簿に持つ対象</returns>
    public static TargetResult Target(string name, params MutantVerdict[] verdicts)
    {
        var mutants = verdicts
            .Select(
                (_, index) =>
                    new Mutant(
                        new MutantId(index),
                        "BinaryOperatorMutator",
                        "/repo/src/A.cs",
                        new SourceSpan(1, 1, 1, 5),
                        "a + b",
                        "a - b",
                        false
                    )
            )
            .ToArray();
        return new TargetResult(
            name,
            mutants,
            mutants.ToDictionary(mutant => mutant.Id, mutant => verdicts[mutant.Id.Value]),
            [
                new(new TestIndex(0), "Calc.Add", 1, "add-uid"),
                new(new TestIndex(1), "Calc.Sub", 1, "sub-uid"),
            ],
            TargetTimings.None,
            [],
            0,
            new Dictionary<MutantId, DetectionRow>()
        );
    }
}
