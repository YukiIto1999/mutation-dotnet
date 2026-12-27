using System.Text.Json.Nodes;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>基準経路の記録の JSON の形の検査。利用者の script が読む欄の名前と値を固定する</summary>
public sealed class ReferenceReportsFacts : IDisposable
{
    private readonly string output = Directory
        .CreateTempSubdirectory("reference-reports-")
        .FullName;

    /// <summary>単体の編集で表せる候補と、表せない候補</summary>
    private static readonly ReferenceMutant Representable = new(
        "k1",
        "BinaryOperatorMutator",
        "Target/Rules.cs",
        "/ws/Target/Rules.cs",
        "00",
        new SourceSpan(3, 9, 3, 14),
        "a + b",
        "a - b",
        null,
        new ReferenceEdit(
            new ReferencePatch(
                40,
                5,
                "a - b",
                "ab",
                new SourceSpan(3, 9, 3, 14),
                new SourceSpan(3, 9, 4, 2)
            ),
            null
        )
    );

    private static readonly TargetProjects Projects = new(
        "/src/Target.csproj",
        "/src/Tests.csproj",
        "Release",
        "net10.0"
    );

    private static readonly ReferenceLayout Layout = new(
        "/scratch",
        "/scratch/source",
        "/scratch/ws",
        "/src",
        ["/src"],
        ["a.cs", "b.cs"],
        ["link"]
    );

    /// <summary>候補の一覧は、鍵を持つ候補だけを実行できる件数に数え、単体の編集で表せない候補と切替 DLL に織り込めない候補に理由を添えること</summary>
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

    /// <summary>判定の記録は、元と変異の実行の結末と、判定の種類ごとの根拠を持つこと</summary>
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
        var (judged, run) = status switch
        {
            "Killed" => (
                (ReferenceVerdict)new ReferenceVerdict.Killed([failed]),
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

    /// <summary>compile の検査器の拒否の記録は、変異の編集と診断を持つこと</summary>
    [Test]
    public async Task The_probe_record_holds_the_edit_and_the_diagnostic()
    {
        var path = new ReferenceReports().WriteProbe(output, Mutant, "CS0029");

        await Assert.That(path).IsEqualTo(Path.Combine(output, "reference", "probe.json"));
        await AssertJsonAsync(
            path,
            $$"""
            {
              "schema": "mutation-compiler-probe/1", {{MutantJson}},
              "documentSha256": "00", "sourceEdit": { "start": 40, "length": 5, "text": "a - b" },
              "verdict": { "status": "CompileError", "stage": "{{Mutation.Application.IReferenceBuilds.ProbeStage}}", "detail": "CS0029" }
            }
            """
        );
    }

    /// <summary>差し替えの記録は、差し替えた assembly の内容の識別と配備された場所を持つこと</summary>
    [Test]
    public async Task The_swap_record_identifies_the_replaced_assemblies()
    {
        var assembly = Path.Combine(output, "Target.dll");
        await File.WriteAllTextAsync(assembly, "abc");

        var path = new ReferenceReports().WriteSwap(
            output,
            Mutant,
            [new CompiledAssembly(assembly, null, ["/out/Target.dll", "/out/plugins/Target.dll"])],
            new NativeTestRun(new NativeTestCompletion.Passed(), [], null, [], null, "", 1),
            new ReferenceVerdict.Survived(3)
        );

        await Assert.That(path).IsEqualTo(Path.Combine(output, "reference", "result.json"));
        await AssertJsonAsync(
            path,
            $$"""
            {
              "schema": "mutation-assembly-swap/2", {{MutantJson}},
              "assemblies": [ { "name": "Target.dll", "sha256": "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "deployed": [ "/out/Target.dll", "/out/plugins/Target.dll" ] } ],
              "mutant": { "completion": "Passed", "command": [], "elapsedMs": 1, "results": [], "outputTail": "" },
              "verdict": { "status": "Survived", "passed": 3 }
            }
            """
        );
    }

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(output, recursive: true);

    /// <summary>対象の一つの変異</summary>
    private static Mutant Mutant { get; } =
        new(
            new MutantId(7),
            "BinaryOperatorMutator",
            "/src/Rules.cs",
            new SourceSpan(3, 9, 3, 14),
            "a + b",
            "a - b",
            false
        )
        {
            ReferenceKey = "k1",
            SourceEdit = new SourcePatch(40, 5, "a - b"),
            SourceDocumentSha256 = "00",
        };

    /// <summary><see cref="Mutant"/> の、検査器と差し替えの記録に共通の欄</summary>
    private const string MutantJson = """
        "key": "k1", "operator": "BinaryOperatorMutator", "document": "/src/Rules.cs",
        "span": { "line": 3, "column": 9, "endLine": 3, "endColumn": 14 }, "original": "a + b", "replacement": "a - b"
        """;

    /// <summary>対象と複写の記述</summary>
    private const string TargetJson = """
        {
          "project": "/src/Target.csproj", "testProject": "/src/Tests.csproj", "configuration": "Release", "framework": "net10.0",
          "roots": [ "/src" ], "omittedIgnored": [], "copiedFiles": 2, "copiedLinks": 1
        }
        """;

    /// <summary><see cref="Representable"/> の記述</summary>
    private const string CandidateJson = """
        {
          "key": "k1", "operator": "BinaryOperatorMutator", "document": "Target/Rules.cs", "documentSha256": "00",
          "span": { "line": 3, "column": 9, "endLine": 3, "endColumn": 14 },
          "original": "a + b", "replacement": "a - b",
          "schemata": { "admissible": true },
          "sourceEdit": {
            "representable": true, "start": 40, "length": 5, "text": "a - b", "sha256": "ab",
            "originalSpan": { "line": 3, "column": 9, "endLine": 3, "endColumn": 14 },
            "mutatedSpan": { "line": 3, "column": 9, "endLine": 4, "endColumn": 2 }
          }
        }
        """;

    /// <summary>書いた記録と期待する記録の、欄の順によらない比較</summary>
    private static async Task AssertJsonAsync(string path, string expected)
    {
        var actual = JsonNode.Parse(await File.ReadAllTextAsync(path));
        await Assert
            .That(JsonNode.DeepEquals(actual, JsonNode.Parse(expected)))
            .IsTrue()
            .Because(actual!.ToJsonString());
    }
}
