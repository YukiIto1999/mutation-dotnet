using System.Text.Json.Nodes;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>
/// 基準経路の記録に書く候補・対象・変異
/// それらに期待する JSON の欄
/// 欄の順によらない比較
/// </summary>
internal static class ReferenceRecordSamples
{
    /// <summary>単体の編集で表せる候補と表せない候補</summary>
    internal static readonly ReferenceMutant Representable = new(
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

    /// <summary>記録に書く対象とテストの project</summary>
    internal static readonly TargetProjects Projects = new(
        "/src/Target.csproj",
        "/src/Tests.csproj",
        "Release",
        "net10.0"
    );

    /// <summary>二つの file と一つの link を写した作業領域の配置</summary>
    internal static readonly ReferenceLayout Layout = new(
        "/scratch",
        "/scratch/source",
        "/scratch/ws",
        "/src",
        ["/src"],
        ["a.cs", "b.cs"],
        ["link"]
    );

    /// <summary>対象の一つの変異</summary>
    internal static Mutant SampleMutant { get; } =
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

    /// <summary>検査器と差し替えの記録に共通する <see cref="SampleMutant"/> の欄</summary>
    internal const string MutantJson = """
        "key": "k1", "operator": "BinaryOperatorMutator", "document": "/src/Rules.cs",
        "span": { "line": 3, "column": 9, "endLine": 3, "endColumn": 14 }, "original": "a + b", "replacement": "a - b"
        """;

    /// <summary>対象と複写の記述</summary>
    internal const string TargetJson = """
        {
          "project": "/src/Target.csproj", "testProject": "/src/Tests.csproj", "configuration": "Release", "framework": "net10.0",
          "roots": [ "/src" ], "omittedIgnored": [], "copiedFiles": 2, "copiedLinks": 1
        }
        """;

    /// <summary><see cref="Representable"/> の記述</summary>
    internal const string CandidateJson = """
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

    /// <summary>書いた記録と期待する記録の間で欄の順によらずに行う比較</summary>
    internal static async Task AssertJsonAsync(string path, string expected)
    {
        var actual = JsonNode.Parse(await File.ReadAllTextAsync(path));
        await Assert
            .That(JsonNode.DeepEquals(actual, JsonNode.Parse(expected)))
            .IsTrue()
            .Because(actual!.ToJsonString());
    }
}
