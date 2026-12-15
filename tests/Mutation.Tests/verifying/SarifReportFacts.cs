using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>SARIF の報告の書き出しの検査</summary>
public sealed class SarifReportFacts
{
    /// <summary>テストが検出しなかった変異と判定を確定できなかった変異だけを、project root 相対の位置で載せること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_undetected_and_unjudged_mutants_become_results_at_their_source_spans()
    {
        MutantVerdict[] verdicts =
        [
            new MutantVerdict.Killed("Calc.Add"), new MutantVerdict.Survived(), new MutantVerdict.NoCoverage(),
            new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("worker exited")), new MutantVerdict.CompileError(),
            new MutantVerdict.TimedOut(), new MutantVerdict.Ignored(),
        ];
        var mutants = verdicts
            .Select((_, index) => new Mutant(new MutantId(index), "BinaryOperatorMutator", "/repo/src/My File.cs", new SourceSpan(3 + index, 9, 3 + index, 14), "a + b", "a - b", false))
            .ToArray();
        var target = new TargetResult(
            "T", mutants, mutants.ToDictionary(mutant => mutant.Id, mutant => verdicts[mutant.Id.Value]), [], TargetTimings.None, [], 0,
            new Dictionary<MutantId, DetectionRow>());
        var path = Path.Combine(Path.GetTempPath(), $"mutation-report-{Guid.NewGuid():N}.sarif");
        try
        {
            SarifReport.Write(new MutationRunResult([new TargetOutcome.Completed(target)], new PhaseTimings(0, 0, 0, 0, 0, 0)), "/repo", path);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            var run = document.RootElement.GetProperty("runs")[0];
            var results = run.GetProperty("results").EnumerateArray().ToArray();

            await Assert.That(document.RootElement.GetProperty("version").GetString()).IsEqualTo("2.1.0");
            await Assert.That(run.GetProperty("originalUriBaseIds").GetProperty("PROJECTROOT").GetProperty("uri").GetString()).IsEqualTo("file:///repo/");
            await Assert.That(results.Select(result => $"{result.GetProperty("ruleId").GetString()}:{result.GetProperty("level").GetString()}"))
                .IsEquivalentTo(["mutant-survived:warning", "mutant-no-coverage:warning", "mutant-unjudged:note"]);
            var location = results[0].GetProperty("locations")[0].GetProperty("physicalLocation");
            await Assert.That(location.GetProperty("artifactLocation").GetProperty("uri").GetString()).IsEqualTo("src/My%20File.cs");
            await Assert.That(location.GetProperty("region").GetProperty("startLine").GetInt32()).IsEqualTo(4);
            await Assert.That(location.GetProperty("region").GetProperty("endColumn").GetInt32()).IsEqualTo(14);
            await Assert.That(results[2].GetProperty("message").GetProperty("text").GetString()).Contains("worker exited");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
