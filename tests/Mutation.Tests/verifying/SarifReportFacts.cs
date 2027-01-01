using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>SARIF の報告の書き出しの検査</summary>
public sealed class SarifReportFacts
{
    /// <summary>テストが検出しなかった変異と判定を確定できなかった変異だけを project root 相対の位置で載せること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_undetected_and_unjudged_mutants_become_results_at_their_source_spans()
    {
        var target = TargetWithEveryVerdict();
        var path = Path.Combine(Path.GetTempPath(), $"mutation-report-{Guid.NewGuid():N}.sarif");
        try
        {
            SarifReport.Write(
                new MutationRunResult(
                    [new TargetOutcome.Completed(target)],
                    new PhaseTimings(0, 0, 0, 0, 0, 0)
                ),
                "/repo",
                path
            );
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            var run = document.RootElement.GetProperty("runs")[0];
            var results = run.GetProperty("results").EnumerateArray().ToArray();

            await AssertSarifHeaderAsync(document.RootElement, run);
            await Assert
                .That(
                    results.Select(result =>
                        $"{result.GetProperty("ruleId").GetString()}:{result.GetProperty("level").GetString()}"
                    )
                )
                .IsEquivalentTo([
                    "mutant-survived:warning",
                    "mutant-no-coverage:warning",
                    "mutant-unjudged:note",
                ]);
            await AssertFirstLocationAsync(results[0]);
            await AssertMutantsAndMessagesAsync(results);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>行を一つずつずらした変異を判定の種類ごとに一つずつ持つ対象の確定結果</summary>
    private static TargetResult TargetWithEveryVerdict()
    {
        MutantVerdict[] verdicts =
        [
            new MutantVerdict.Killed("Calc.Add"),
            new MutantVerdict.Survived(),
            new MutantVerdict.NoCoverage(),
            new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("worker exited")),
            new MutantVerdict.CompileError(),
            new MutantVerdict.TimedOut(),
            new MutantVerdict.Ignored(),
        ];
        var mutants = verdicts
            .Select(
                (_, index) =>
                    new Mutant(
                        new MutantId(index),
                        "BinaryOperatorMutator",
                        "/repo/src/My File.cs",
                        new SourceSpan(3 + index, 9, 3 + index, 14),
                        "a + b",
                        "a - b",
                        false
                    )
            )
            .ToArray();
        return new TargetResult(
            "T",
            mutants,
            mutants.ToDictionary(mutant => mutant.Id, mutant => verdicts[mutant.Id.Value]),
            [],
            TargetTimings.None,
            [],
            0,
            new Dictionary<MutantId, DetectionRow>()
        );
    }

    /// <summary>SARIF の版と schema・道具の名前・project root の基準 URI の確認</summary>
    private static async Task AssertSarifHeaderAsync(JsonElement root, JsonElement run)
    {
        await Assert
            .That($"{root.GetProperty("version")} {root.GetProperty("$schema")}")
            .IsEqualTo("2.1.0 https://json.schemastore.org/sarif-2.1.0.json");
        await Assert
            .That(run.GetProperty("tool").GetProperty("driver").GetProperty("name").GetString())
            .IsEqualTo("mutation-dotnet");
        await Assert
            .That(
                run.GetProperty("originalUriBaseIds")
                    .GetProperty("PROJECTROOT")
                    .GetProperty("uri")
                    .GetString()
            )
            .IsEqualTo("file:///repo/");
    }

    /// <summary>結果の位置が project root 相対の file と変異の開始行と終了列を指すことの確認</summary>
    private static async Task AssertFirstLocationAsync(JsonElement result)
    {
        var location = result.GetProperty("locations")[0].GetProperty("physicalLocation");
        await Assert
            .That(
                $"{location.GetProperty("artifactLocation").GetProperty("uriBaseId")}/{location.GetProperty("artifactLocation").GetProperty("uri")}"
            )
            .IsEqualTo("PROJECTROOT/src/My%20File.cs");
        await Assert
            .That(location.GetProperty("region").GetProperty("startLine").GetInt32())
            .IsEqualTo(4);
        await Assert
            .That(location.GetProperty("region").GetProperty("endColumn").GetInt32())
            .IsEqualTo(14);
    }

    /// <summary>結果ごとの変異の識別子の確認と判定を述べる文の確認</summary>
    private static async Task AssertMutantsAndMessagesAsync(JsonElement[] results)
    {
        await Assert
            .That(
                results.Select(result =>
                    result.GetProperty("properties").GetProperty("mutantId").GetString()!
                )
            )
            .IsEquivalentTo(["T:1", "T:2", "T:3"]);
        await Assert
            .That(
                results.Select(result =>
                    result.GetProperty("message").GetProperty("text").GetString()!
                )
            )
            .IsEquivalentTo([
                "Survived: `a + b` → `a - b` (BinaryOperatorMutator) passed every test that reached it.",
                "NoCoverage: no test reached `a + b` → `a - b` (BinaryOperatorMutator).",
                "Pending: `a + b` → `a - b` (BinaryOperatorMutator). Unjudged: the test runner failed, so no test result exists for this mutant; it is not counted as detected (worker exited)",
            ]);
    }
}
