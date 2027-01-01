using System.Text.Json;
using System.Text.Json.Serialization;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reports;

/// <summary>テストが検出しなかった変異と判定を確定できなかった変異の SARIF 2.1.0 での書き出し</summary>
/// <remarks>
/// 生存と未被覆は warning
/// 判定を確定できなかった変異は note
/// 載せない判定は検出・時間超過・compile error・除外
/// 位置は互換レポートと同じく project root からの相対 path と 1 始まりの行と桁
/// 終わりの桁が指すのは範囲の直後
/// </remarks>
public static class SarifReport
{
    /// <summary>SARIF の property 名に合わせた camelCase の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>規則の識別子と利用者に示す一行の説明と既定の重大度</summary>
    private static readonly (string Id, string Text, string Level)[] Rules =
    [
        ("mutant-survived", "A mutant passed every test that reached it", "warning"),
        ("mutant-no-coverage", "No test reached the mutant", "warning"),
        ("mutant-unjudged", "The mutant could not be judged", "note"),
    ];

    /// <summary>対象をまたいで確定結果を一つの run にまとめて SARIF で書き出す処理</summary>
    /// <param name="result">実行全体の確定結果</param>
    /// <param name="projectRoot">位置の相対 path の基準</param>
    /// <param name="outputPath">書き出す file の path</param>
    public static void Write(MutationRunResult result, string projectRoot, string outputPath)
    {
        var findings = result
            .Completed.SelectMany(target =>
                target.Mutants.Select(mutant => Finding(target, mutant, projectRoot))
            )
            .OfType<object>()
            .ToArray();
        var report = new Dictionary<string, object>
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new[]
            {
                new
                {
                    tool = new
                    {
                        driver = new
                        {
                            name = "mutation-dotnet",
                            semanticVersion = typeof(SarifReport)
                                .Assembly.GetName()
                                .Version?.ToString(3),
                            rules = Rules.Select(rule => new
                            {
                                id = rule.Id,
                                shortDescription = new { text = rule.Text },
                                defaultConfiguration = new { level = rule.Level },
                            }),
                        },
                    },
                    originalUriBaseIds = new Dictionary<string, object>
                    {
                        ["PROJECTROOT"] = new
                        {
                            uri = new Uri(
                                Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot))
                                    + Path.DirectorySeparatorChar
                            ).AbsoluteUri,
                        },
                    },
                    results = findings,
                },
            },
        };
        File.WriteAllText(outputPath, JsonSerializer.Serialize(report, Serializer));
    }

    /// <summary>変異一件の SARIF の結果(載せない判定なら不在)</summary>
    private static object? Finding(TargetResult target, Mutant mutant, string projectRoot)
    {
        var (rule, message) = target.Verdicts[mutant.Id] switch
        {
            MutantVerdict.Survived => (
                Rules[0],
                $"Survived: `{mutant.Original}` → `{mutant.Replacement}` ({mutant.OperatorName}) passed every test that reached it."
            ),
            MutantVerdict.NoCoverage => (
                Rules[1],
                $"NoCoverage: no test reached `{mutant.Original}` → `{mutant.Replacement}` ({mutant.OperatorName})."
            ),
            MutantVerdict.Unjudged unjudged => (
                Rules[2],
                $"Pending: `{mutant.Original}` → `{mutant.Replacement}` ({mutant.OperatorName}). {RunStateReport.Reason(unjudged.Cause)}"
            ),
            _ => default,
        };
        if (rule.Id is null)
        {
            return null;
        }

        return new
        {
            ruleId = rule.Id,
            level = rule.Level,
            message = new { text = message },
            locations = new[]
            {
                new
                {
                    physicalLocation = new
                    {
                        artifactLocation = new
                        {
                            uri = RelativeUri(projectRoot, mutant.FilePath),
                            uriBaseId = "PROJECTROOT",
                        },
                        region = new
                        {
                            startLine = mutant.Span.Line,
                            startColumn = mutant.Span.Column,
                            endLine = mutant.Span.EndLine,
                            endColumn = mutant.Span.EndColumn,
                        },
                    },
                },
            },
            properties = new
            {
                mutantId = $"{target.Name}:{mutant.Id.Value}",
                mutatorName = mutant.OperatorName,
                original = mutant.Original,
                replacement = mutant.Replacement,
            },
        };
    }

    /// <summary>project root からの相対 path (区切りは `/` で各部分は URI の規則で符号化)</summary>
    private static string RelativeUri(string projectRoot, string path) =>
        string.Join(
            '/',
            Path.GetRelativePath(projectRoot, path)
                .Replace('\\', '/')
                .Split('/')
                .Select(Uri.EscapeDataString)
        );
}
