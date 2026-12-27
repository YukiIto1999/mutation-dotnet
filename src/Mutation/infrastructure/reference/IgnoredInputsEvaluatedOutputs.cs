using System.Collections;
using Microsoft.Build.Framework;
using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Infrastructure.Msbuild;

namespace Mutation.Infrastructure.Reference;

internal static partial class IgnoredInputs
{
    /// <summary>build の評価から生成先を特定する MSBuild property</summary>
    private static readonly HashSet<string> OutputProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "ArtifactsPath",
        "BaseOutputPath",
        "BaseIntermediateOutputPath",
        "MSBuildProjectExtensionsPath",
        "OutputPath",
        "IntermediateOutputPath",
    };

    /// <summary>隔離した build が評価した領域内の生成先</summary>
    /// <remarks>評価した project を含む directory は生成物だけの置き場でないので、生成先に数えない</remarks>
    /// <param name="workspace">隔離した build の元となる directory</param>
    /// <param name="binlog">隔離した build の評価を持つ binlog</param>
    /// <returns>作業領域内の生成先の絶対 path の集合</returns>
    /// <exception cref="InvalidOperationException">評価の記録が欠けたか曖昧な binlog</exception>
    internal static HashSet<string> EvaluatedOutputs(string workspace, string binlog)
    {
        var outputs = new HashSet<string>(StringComparer.Ordinal);
        var projects = new Dictionary<int, string?>();
        var finished = new HashSet<int>();
        string? ambiguous = null;
        var unreadable = BinlogEvents.Replay(
            binlog,
            static record =>
                record.RecordKind
                    is BinaryLogRecordKind.ProjectEvaluationStarted
                        or BinaryLogRecordKind.ProjectEvaluationFinished,
            Observe
        );
        if ((unreadable ?? ambiguous) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        outputs.RemoveWhere(output =>
            projects.Values.Any(project =>
                !string.IsNullOrEmpty(project) && WorkspacePaths.Contains(output, project)
            )
        );
        return outputs;

        void Observe(BuildEventArgs args)
        {
            switch (args)
            {
                case ProjectEvaluationStartedEventArgs { BuildEventContext: { } context } started:
                    if (!projects.TryAdd(context.EvaluationId, started.ProjectFile))
                    {
                        ambiguous ??= $"評価 {context.EvaluationId} の開始が重複";
                    }
                    break;
                case ProjectEvaluationFinishedEventArgs
                {
                    BuildEventContext: { } context
                } evaluation:
                    if (!finished.Add(context.EvaluationId))
                    {
                        ambiguous ??= $"評価 {context.EvaluationId} の終了が重複";
                    }
                    else if (
                        evaluation.Properties is { } properties
                        && projects.TryGetValue(context.EvaluationId, out var project)
                        && !string.IsNullOrEmpty(project)
                        && Path.IsPathFullyQualified(project)
                        && WorkspacePaths.Contains(workspace, project)
                    )
                    {
                        ambiguous ??= AddOutputs(workspace, project, properties, outputs);
                    }

                    break;
            }
        }
    }

    /// <summary>一件の評価の property から生成先の値を追加</summary>
    /// <param name="workspace">隔離した build の作業領域</param>
    /// <param name="project">評価した作業領域の project の絶対 path</param>
    /// <param name="properties">評価の終わりに記録した property</param>
    /// <param name="outputs">作業領域内の生成先を追加する集合</param>
    /// <returns>生成先を一意に読めない理由か不在</returns>
    private static string? AddOutputs(
        string workspace,
        string project,
        IEnumerable properties,
        HashSet<string> outputs
    )
    {
        if (properties is not IEnumerable<KeyValuePair<string, string>> pairs)
        {
            return $"'{project}' の評価の property が名前と値の組でない";
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directory = Path.GetDirectoryName(project)!;
        foreach (var (name, value) in pairs)
        {
            if (!OutputProperties.Contains(name))
            {
                continue;
            }

            if (!seen.Add(name))
            {
                return $"'{project}' の評価に property '{name}' が重複";
            }

            if (!string.IsNullOrWhiteSpace(value))
            {
                var path = WorkspacePaths.Trimmed(
                    Path.GetFullPath(value.Replace('\\', Path.DirectorySeparatorChar), directory)
                );
                if (WorkspacePaths.Contains(workspace, path))
                {
                    outputs.Add(path);
                }
            }
        }

        return null;
    }
}
