using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>報告の変異ごとの proof の検査</summary>
public sealed class StrykerReportProofFacts
{
    /// <summary>判定と最初の実行の記録から、判定を確かめた方法と経路が決まること</summary>
    /// <remarks>
    /// 隔離の記録を持たない実行は strict では証明付き共有実行、review では事前状態を確かめない共有 worker。
    /// 実行の記録の無い検出と生存は継承、実行の記録の無い未被覆は対照で決まった判定、判定し直しの後の記録は方法を変えない
    /// </remarks>
    /// <param name="policy">走行の判定方針</param>
    /// <param name="shared">隔離でない実行で判定した変異の proof</param>
    /// <returns>書き出しと読み戻しまで含む非同期検査</returns>
    [Test]
    [Arguments("strict", "walk")]
    [Arguments("strict+recheck", "walk")]
    [Arguments("review", "shared")]
    public async Task Each_mutant_names_how_its_verdict_was_established(string policy, string shared)
    {
        var verdicts = new Dictionary<MutantId, MutantVerdict>
        {
            [new MutantId(0)] = new MutantVerdict.Killed("Calc.Add"),
            [new MutantId(1)] = new MutantVerdict.Survived(),
            [new MutantId(2)] = new MutantVerdict.Killed("Calc.Sub"),
            [new MutantId(3)] = new MutantVerdict.NoCoverage(),
            [new MutantId(4)] = new MutantVerdict.CompileError(),
            [new MutantId(5)] = new MutantVerdict.Survived(),
        };
        MutantTiming[] timings =
        [
            new(new MutantId(0), 10, 1),
            new(new MutantId(1), 20, 3, Isolated: true),
            new(new MutantId(0), 30, 3, Isolated: true),
            new(new MutantId(5), 40, 3, Isolated: true),
        ];

        var mutants = await WriteAsync(verdicts, timings, policy, sourceMutant: new MutantId(5));

        await Assert.That(string.Join(',', mutants.Select(m => m.GetProperty("proof").GetString())))
            .IsEqualTo($"{shared},isolated,inherited,coverage,compiler,source");
        await Assert.That(string.Join(',', mutants.Select(m => m.GetProperty("engine").GetString())))
            .IsEqualTo("schemata,schemata,schemata,schemata,schemata,source");
    }

    /// <summary>build が拒否した変異の理由に、拒否した診断が残ること。診断の無い拒否では理由を書かない</summary>
    /// <returns>書き出しと読み戻しまで含む非同期検査</returns>
    [Test]
    public async Task A_rejected_mutant_names_the_diagnostic_that_failed_the_build()
    {
        var verdicts = new Dictionary<MutantId, MutantVerdict>
        {
            [new MutantId(0)] = new MutantVerdict.CompileError("A.cs(3,5): error CS0162: Unreachable code detected"),
            [new MutantId(1)] = new MutantVerdict.CompileError(),
        };

        var mutants = await WriteAsync(verdicts, [], "strict", sourceMutant: new MutantId(0));

        await Assert.That(mutants[0].GetProperty("statusReason").GetString())
            .IsEqualTo("Rejected by the build: A.cs(3,5): error CS0162: Unreachable code detected");
        await Assert.That(mutants[1].TryGetProperty("statusReason", out _)).IsFalse();
    }

    /// <summary>指定の判定と実行の記録を持つ対象一件の報告の書き出しと変異の連番順の読み戻し</summary>
    /// <param name="verdicts">変異の連番から確定結果への対応</param>
    /// <param name="timings">変異ごとの実行の記録</param>
    /// <param name="policy">走行の判定方針</param>
    /// <param name="sourceMutant">単体ソースで検査した変異</param>
    /// <returns>書き出した報告の変異の列</returns>
    private static async Task<JsonElement[]> WriteAsync(
        Dictionary<MutantId, MutantVerdict> verdicts,
        MutantTiming[] timings,
        string policy,
        MutantId sourceMutant
    )
    {
        var mutants = verdicts
            .Keys.Select(id => new Mutant(id, "BinaryOperatorMutator", "/repo/src/A.cs", new SourceSpan(1, 1, 1, 5), "a + b", "a - b", false))
            .ToArray();
        var target = new TargetResult("T", mutants, verdicts, [], TargetTimings.None, timings, 0, new Dictionary<MutantId, DetectionRow>())
        {
            SourceMutantIds = new HashSet<MutantId> { sourceMutant },
        };
        var result = new MutationRunResult([new TargetOutcome.Completed(target)], new PhaseTimings(0, 0, 0, 0, 0, 0)) { ExecutionPolicy = policy };
        var path = Path.Combine(Path.GetTempPath(), $"mutation-report-{Guid.NewGuid():N}.json");
        try
        {
            StrykerReport.Write(result, "/repo", path);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            return document
                .RootElement.GetProperty("files")
                .GetProperty("src/A.cs")
                .GetProperty("mutants")
                .EnumerateArray()
                .Select(m => m.Clone())
                .ToArray();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
