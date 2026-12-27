using System.Collections;
using Microsoft.Build.Framework;
using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;

namespace Mutation.Infrastructure.Reference;

/// <summary>基準経路で複写しなかった Git の無視対象のうち、build とテストの入力でありうるものの検出</summary>
/// <remarks>
/// build の生成先と道具の出力先は clean と clone で失われる場所なので、中の file を一件ずつ確かめずに省く。
/// 一件ずつの再生成を求めると、テストの結果、別の構成の生成物、消した project の残りがある普通の作業木を全て拒む
/// </remarks>
internal static class IgnoredInputs
{
    /// <summary>診断に並べる path の上限</summary>
    private const int Shown = 10;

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

    /// <summary>省いた無視対象が全て、build の生成先か道具の出力先か利用者が省略を宣言した path かの確認</summary>
    /// <param name="layout">元の作業木の無視対象を保持する配置</param>
    /// <param name="binlog">元の build が隔離した作業領域で書いた binlog</param>
    /// <returns>入力でありうる無視対象を並べた診断か不在</returns>
    public static ReferenceFailure? Check(ReferenceLayout layout, string binlog)
    {
        if (layout.IgnoredPaths.Count == 0)
        {
            return null;
        }

        try
        {
            var outputs = EvaluatedOutputs(layout.Workspace, binlog);
            // Git は無視対象だけの directory を、その中の directory とともに並べる
            var roots = layout.IgnoredPaths.ToHashSet(StringComparer.Ordinal);
            string[] unexplained =
            [
                .. roots
                    .Where(path => !Ancestors(path).Any(roots.Contains))
                    .Select(path => Unexplained(layout, path, outputs))
                    .OfType<string>(),
            ];
            return unexplained.Length == 0 ? null : Refuse(layout.Base, unexplained);
        }
        catch (Exception error)
            when (error
                    is IOException
                        or InvalidDataException
                        or NotSupportedException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or FormatException
                        or InvalidOperationException
            )
        {
            return new ReferenceFailure(
                "inputs",
                $"Git の無視対象が build の生成先かを確かめられない: {error.Message}"
            );
        }
    }

    /// <summary>入力でありうる無視対象がある場合の利用者向け診断</summary>
    /// <param name="root">表示する相対 path の基点</param>
    /// <param name="paths">入力でありうる無視対象の絶対 path</param>
    /// <returns>対象と対処を含む入力の失敗</returns>
    private static ReferenceFailure Refuse(string root, string[] paths)
    {
        var listed = string.Join(
            "、",
            paths.Take(Shown).Select(path => $"'{Path.GetRelativePath(root, path)}'")
        );
        var rest = paths.Length > Shown ? $" ほか {paths.Length - Shown} 件" : "";
        return new(
            "inputs",
            $"Git の無視対象 {listed}{rest} は build の生成先でも道具の出力先でもなく、build とテストの入力でないと示せない。読まないものは --omit-ignored で宣言し、秘密でない入力は Git の無視対象から外す。どちらもできなければ root の外へ移すか、必要な入力だけを含む作業木でやり直す"
        );
    }

    /// <summary>build の生成先でも道具の出力先でもない無視対象の検出。省略を宣言した無視対象は収集の時点で除く</summary>
    /// <remarks>無視された directory は、その中に省ける path がありうるときだけ開き、link は辿らない</remarks>
    /// <param name="layout">元の作業木と作業領域の対応</param>
    /// <param name="path">省略を宣言していない無視対象の絶対 path</param>
    /// <param name="outputs">隔離した build が評価した作業領域の生成先</param>
    /// <returns>入力でありうる最初の path か不在</returns>
    private static string? Unexplained(ReferenceLayout layout, string path, HashSet<string> outputs)
    {
        var copy = layout.ToWorkspace(path);
        if (
            outputs.Any(output => WorkspacePaths.Contains(output, copy))
            || IsProjectOutput(path)
            || IsToolOutput(layout, path)
        )
        {
            return null;
        }

        var opened =
            new DirectoryInfo(path) is { Exists: true, LinkTarget: null }
            && (
                layout.Omissions.Reaches(path)
                || outputs.Any(output => WorkspacePaths.Contains(copy, output))
                || (layout.OutputRoot is { } root && WorkspacePaths.Contains(path, root))
                || IsProjectDirectory(path)
            );
        return opened
            ? Directory
                .EnumerateFileSystemEntries(path)
                .Where(entry => !layout.Omissions.Omits(entry))
                .Select(entry => Unexplained(layout, entry, outputs))
                .FirstOrDefault(found => found is not null)
            : path;
    }

    /// <summary>path を含む directory の列。path 自身は含まない</summary>
    private static IEnumerable<string> Ancestors(string path)
    {
        for (
            var directory = Path.GetDirectoryName(path);
            directory is not null;
            directory = Path.GetDirectoryName(directory)
        )
        {
            yield return directory;
        }
    }

    /// <summary>この走行の報告の出力先か、既定の名前の出力先か</summary>
    private static bool IsToolOutput(ReferenceLayout layout, string path) =>
        (layout.OutputRoot is { } root && WorkspacePaths.Contains(root, path))
        || Path.GetFileName(path) == RunLayout.DefaultDirectory;

    /// <summary>SDK が project の directory に作る既定の名前の生成先か。この build が評価していない project と構成のものも含む</summary>
    private static bool IsProjectOutput(string path) =>
        Path.GetFileName(path) is "bin" or "obj" or "TestResults"
        && Path.GetDirectoryName(path) is { } parent
        && IsProjectDirectory(parent);

    /// <summary>project の file か、消した project の restore の記録を持つ directory か</summary>
    private static bool IsProjectDirectory(string directory) =>
        Directory.EnumerateFiles(directory, "*.*proj").Any()
        || File.Exists(Path.Combine(directory, "obj", "project.assets.json"));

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
