using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;

namespace Mutation.Tests;

/// <summary>三件のテストを持つ対象一件について互換 schema の報告を書いて読み戻す場面(報告の検査に共通)</summary>
internal static class StrykerReportScene
{
    /// <summary>報告内の相対 path の基準</summary>
    public const string ProjectRoot = "/repo";

    /// <summary>連番順の三件のテストの素性</summary>
    public static readonly TestCaseInfo[] Roster =
    [
        new(new TestIndex(0), "Calc.Add", 1),
        new(new TestIndex(1), "Calc.Sub", 1),
        new(new TestIndex(2), "Calc.Mul", 1),
    ];

    /// <summary>指定の判定と行を持つ対象一件の報告の書き出しと変異の連番順の読み戻し</summary>
    /// <param name="verdicts">変異の連番から確定結果への対応</param>
    /// <param name="detections">変異の連番から検出行列の行への対応</param>
    /// <param name="read">報告から読む配列(不在なら変異の列)</param>
    /// <param name="shape">書き出す前の対象の結果の変え方(不在ならそのまま)</param>
    /// <returns>書き出した報告から読んだ配列</returns>
    public static async Task<JsonElement[]> WriteAsync(
        Dictionary<MutantId, MutantVerdict> verdicts,
        Dictionary<MutantId, DetectionRow> detections,
        Func<JsonElement, JsonElement>? read = null,
        Func<TargetResult, TargetResult>? shape = null
    )
    {
        var mutants = verdicts
            .Keys.Select(id => new Mutant(
                id,
                "BinaryOperatorMutator",
                "/repo/src/A.cs",
                new SourceSpan(1, 1, 1, 5),
                "a + b",
                "a - b",
                false
            ))
            .ToArray();
        var target = new TargetResult(
            "T",
            mutants,
            verdicts,
            Roster,
            TargetTimings.None,
            [],
            0,
            detections
        );
        var result = new MutationRunResult(
            [new TargetOutcome.Completed(shape?.Invoke(target) ?? target)],
            new PhaseTimings(0, 0, 0, 0, 0, 0)
        );
        var path = Path.Combine(Path.GetTempPath(), $"mutation-report-{Guid.NewGuid():N}.json");
        try
        {
            StrykerReport.Write(result, ProjectRoot, path);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            read ??= report =>
                report.GetProperty("files").GetProperty("src/A.cs").GetProperty("mutants");
            return read(document.RootElement).EnumerateArray().Select(m => m.Clone()).ToArray();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>名簿の連番による検出行列の行の組み立て</summary>
    /// <param name="planned">実行を求めたテストの連番</param>
    /// <param name="failed">失敗したテストの連番</param>
    /// <param name="notRun">結果を観測できなかったテストの連番</param>
    /// <returns>指定の連番を持つ行</returns>
    public static DetectionRow Row(int[] planned, int[] failed, int[] notRun) =>
        new(Indexes(planned), Indexes(failed), Indexes(notRun));

    /// <summary>文字列の配列の欄の順序を保つ連結</summary>
    /// <param name="mutant">報告の変異一件</param>
    /// <param name="name">欄の名前</param>
    /// <returns>要素をコンマで区切った文字列</returns>
    public static string Strings(JsonElement mutant, string name) =>
        string.Join(',', mutant.GetProperty(name).EnumerateArray().Select(e => e.GetString()));

    /// <summary>整数からのテスト連番の列</summary>
    /// <param name="values">連番の値</param>
    /// <returns>指定順のテスト連番の列</returns>
    private static TestIndex[] Indexes(int[] values) =>
        values.Select(v => new TestIndex(v)).ToArray();
}
