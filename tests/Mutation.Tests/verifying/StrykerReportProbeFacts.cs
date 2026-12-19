using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>compile の検査器が判定できなかった単体ソースの候補の、報告への記述の検査</summary>
public sealed class StrykerReportProbeFacts
{
    /// <summary>検査器が判定できなかった理由は、SDK の build による判定にも未判定の理由にも残る</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_probe_unavailable_reason_survives_in_the_status_reason()
    {
        var verdicts = new Dictionary<MutantId, MutantVerdict>
        {
            [new MutantId(0)] = new MutantVerdict.Survived(),
            [new MutantId(1)] = new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("baseline-abnormal")),
            [new MutantId(2)] = new MutantVerdict.Survived(),
        };
        var unavailable = new Dictionary<MutantId, string>
        {
            [new MutantId(0)] = "compiler の検査器: 開けない",
            [new MutantId(1)] = "compiler の検査器: 開けない",
        };

        var mutants = await WriteAsync(verdicts, unavailable);

        await Assert.That(mutants[0].GetProperty("statusReason").GetString())
            .IsEqualTo("Compiler probe unavailable, judged by the SDK build (compiler の検査器: 開けない)");
        await Assert.That(mutants[1].GetProperty("statusReason").GetString()!)
            .EndsWith("; compiler probe unavailable (compiler の検査器: 開けない)");
        await Assert.That(mutants[2].TryGetProperty("statusReason", out _)).IsFalse();
    }

    /// <summary>単体ソースの候補として報告を書き出し、変異の連番順に読み戻す</summary>
    /// <param name="verdicts">変異の連番から確定結果への対応</param>
    /// <param name="unavailable">検査器が判定できなかった変異と理由</param>
    /// <returns>書き出した報告の変異の列</returns>
    private static async Task<JsonElement[]> WriteAsync(Dictionary<MutantId, MutantVerdict> verdicts, Dictionary<MutantId, string> unavailable)
    {
        var mutants = verdicts
            .Keys.Select(id => new Mutant(id, "BinaryOperatorMutator", "/repo/src/A.cs", new SourceSpan(1, 1, 1, 5), "a + b", "a - b", false))
            .ToArray();
        var target = new TargetResult("T", mutants, verdicts, [], TargetTimings.None, [], 0, new Dictionary<MutantId, DetectionRow>())
        {
            SourceMutantIds = verdicts.Keys.ToHashSet(),
            ProbeUnavailable = unavailable,
        };
        var result = new MutationRunResult([new TargetOutcome.Completed(target)], new PhaseTimings(0, 0, 0, 0, 0, 0));
        var path = Path.Combine(Path.GetTempPath(), $"mutation-report-{Guid.NewGuid():N}.json");
        try
        {
            StrykerReport.Write(result, "/repo", path);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            return [.. document.RootElement.GetProperty("files").GetProperty("src/A.cs").GetProperty("mutants").EnumerateArray().Select(m => m.Clone())];
        }
        finally
        {
            File.Delete(path);
        }
    }
}
