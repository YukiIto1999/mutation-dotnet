using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using static Mutation.Tests.ReferenceRecordSamples;

namespace Mutation.Tests;

/// <summary>
/// 基準経路の記録で使う JSON の形の検査
/// 利用者の script が読む欄の名前と値の固定
/// </summary>
public sealed class ReferenceReportsFacts : IDisposable
{
    /// <summary>記録を書き出す一時 directory</summary>
    private readonly string output = Directory
        .CreateTempSubdirectory("reference-reports-")
        .FullName;

    /// <summary>候補の一覧は鍵を持つ候補だけを実行できる件数に数え単体の編集で表せない候補と切替 DLL に織り込めない候補に理由を添えること</summary>
    [Test]
    public async Task The_catalog_records_every_candidate_and_why_it_cannot_run()
    {
        var unrepresentable = Representable with
        {
            Key = null,
            DocumentSha256 = null,
            SchemataExclusion = "const の値",
            Edit = new ReferenceEdit(null, "前処理の指示をまたぐ"),
        };

        var path = new ReferenceReports().WriteCandidates(
            output,
            new(Projects, Layout, [Representable, unrepresentable])
        );

        await Assert.That(path).IsEqualTo(Path.Combine(output, "reference", "candidates.json"));
        await AssertJsonAsync(
            path,
            $$"""
            {
              "schema": "mutation-reference-candidates/1",
              "target": {{TargetJson}},
              "candidateCount": 2, "executableCount": 1,
              "candidates": [
                {{CandidateJson}},
                {
                  "operator": "BinaryOperatorMutator", "document": "Target/Rules.cs",
                  "span": { "line": 3, "column": 9, "endLine": 3, "endColumn": 14 },
                  "original": "a + b", "replacement": "a - b",
                  "schemata": { "admissible": false, "reason": "const の値" },
                  "sourceEdit": { "representable": false, "reason": "前処理の指示をまたぐ" }
                }
              ]
            }
            """
        );
    }

    /// <summary>判定の記録は元と変異の実行の結末と判定の種類ごとの根拠を持つこと</summary>
    /// <param name="status">判定の種類</param>
    /// <param name="verdict">判定の記述</param>
    /// <param name="mutant">変異の実行か build の失敗の記述</param>
    [Test]
    [Arguments(
        "Killed",
        """{ "status": "Killed", "killedBy": [ { "testId": "t-1", "name": "Calc.Add" } ] }""",
        """ "mutant": { "completion": "TestsFailed", "exitCode": 2, "command": [ "dotnet", "Tests.dll" ], "elapsedMs": 12.5, "reportPath": "/r.trx", "results": [ { "testId": "t-1", "name": "Calc.Add", "outcome": "Failed", "rawOutcome": "Error" } ], "outputTail": "tail" }"""
    )]
    [Arguments(
        "Survived",
        """{ "status": "Survived", "passed": 1 }""",
        """ "mutant": { "completion": "Passed", "exitCode": 0, "command": [], "elapsedMs": 1, "results": [], "outputTail": "" }"""
    )]
    [Arguments(
        "CompileError",
        """{ "status": "CompileError", "detail": "CS0029" }""",
        """ "mutantBuildFailure": { "stage": "build", "detail": "CS0029" }"""
    )]
    [Arguments(
        "Unjudged",
        """{ "status": "Unjudged", "reason": "mutant-abnormal", "detail": "host が落ちた" }""",
        """ "mutant": { "completion": "Abnormal", "detail": "host が落ちた", "command": [], "elapsedMs": 1, "results": [], "outputTail": "" }"""
    )]
    public async Task The_result_records_both_runs_and_the_ground_of_the_verdict(
        string status,
        string verdict,
        string mutant
    )
    {
        var failed = new NativeTestResult("t-1", "Calc.Add", NativeTestOutcome.Failed, "Error");
        var baseline = new NativeTestRun(new NativeTestCompletion.Passed(), [], 0, [], null, "", 1);
        var (judged, run) = JudgedRun(status, failed, baseline);
        var launch = new NativeTestLaunch(
            status == "Killed" ? NativeRunner.TestingPlatformApplication : NativeRunner.Vstest,
            "/ws/Tests.csproj",
            "/ws/Tests.dll",
            "Release"
        );

        var path = new ReferenceReports().WriteResult(
            output,
            new(
                Projects,
                Layout,
                Representable,
                launch,
                ["uid-1"],
                baseline,
                run,
                status == "CompileError" ? new ReferenceFailure("build", "CS0029") : null,
                judged
            )
        );

        await Assert.That(path).IsEqualTo(Path.Combine(output, "reference", "result.json"));
        await AssertJsonAsync(
            path,
            $$"""
            {
              "schema": "mutation-reference-result/1",
              "target": {{TargetJson}},
              "key": "k1", "candidate": {{CandidateJson}},
              "runner": { "kind": "{{(
                status == "Killed" ? "mtp-app" : "vstest"
            )}}", "testProject": "/ws/Tests.csproj", "targetPath": "/ws/Tests.dll" },
              "testUids": [ "uid-1" ],
              "baseline": { "completion": "Passed", "exitCode": 0, "command": [], "elapsedMs": 1, "results": [], "outputTail": "" },
              {{mutant}},
              "verdict": {{verdict}}
            }
            """
        );
    }

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(output, recursive: true);

    /// <summary>判定の種類ごとに記録する判定と変異の実行(build の失敗なら実行は不在)</summary>
    /// <param name="status">判定の種類</param>
    /// <param name="failed">検出したテストの記録</param>
    /// <param name="baseline">元の実行(生存では変異の実行にも使用)</param>
    /// <returns>判定と変異の実行</returns>
    private static (ReferenceVerdict Judged, NativeTestRun? Run) JudgedRun(
        string status,
        NativeTestResult failed,
        NativeTestRun baseline
    ) =>
        status switch
        {
            "Killed" => (
                new ReferenceVerdict.Killed([failed]),
                new NativeTestRun(
                    new NativeTestCompletion.TestsFailed(2),
                    [failed],
                    2,
                    ["dotnet", "Tests.dll"],
                    "/r.trx",
                    "tail",
                    12.5
                )
            ),
            "Survived" => (new ReferenceVerdict.Survived(1), baseline),
            "CompileError" => (new ReferenceVerdict.CompileError("CS0029"), null),
            _ => (
                new ReferenceVerdict.Unjudged("mutant-abnormal", "host が落ちた"),
                new NativeTestRun(
                    new NativeTestCompletion.Abnormal("host が落ちた"),
                    [],
                    null,
                    [],
                    null,
                    "",
                    1
                )
            ),
        };
}
