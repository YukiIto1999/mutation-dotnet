using System.Collections;
using Microsoft.Build.Framework;
using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>基準経路で複写しなかった Git の無視対象を省略できる根拠の照合</summary>
/// <remarks>利用者が省略を宣言した無視対象は根拠を求めずに省き、宣言が中を名指す無視された directory は中身を一件ずつ照合</remarks>
internal static class IgnoredInputs
{
    /// <summary>build の評価から生成先を特定する MSBuild property</summary>
    private static readonly HashSet<string> OutputProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "BaseOutputPath",
        "BaseIntermediateOutputPath",
        "MSBuildProjectExtensionsPath",
        "OutputPath",
        "IntermediateOutputPath",
    };

    /// <summary>link や device を通常の file と区別するための属性の範囲</summary>
    private const FileAttributes Kind = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device;

    /// <summary>無視対象が隔離した元の build で再生成できるかの確認</summary>
    /// <param name="layout">元の作業木の無視対象を保持する配置</param>
    /// <param name="binlog">元の build が隔離した作業領域で書いた binlog</param>
    /// <param name="output">この操作専用の報告の出力 directory</param>
    /// <returns>省略を認められない最初の path の診断か不在</returns>
    public static ReferenceFailure? Check(ReferenceLayout layout, string binlog, string output)
    {
        if (layout.IgnoredPaths.Count == 0)
        {
            return null;
        }

        try
        {
            var outputs = EvaluatedOutputs(layout.Workspace, binlog);
            var reports = NativeArtifacts(output);
            foreach (var original in layout.IgnoredPaths)
            {
                var root = layout.Roots.First(candidate => WorkspacePaths.Contains(candidate, original));
                var unproven = PlainAncestors(root, Path.GetDirectoryName(original)!)
                    ? Unproven(layout.Workspace, original, layout.ToWorkspace(original), outputs, reports, layout.Omissions)
                    : original;
                if (unproven is not null)
                {
                    return Refuse(layout.Base, unproven);
                }
            }

            return null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or ArgumentException or FormatException or InvalidOperationException)
        {
            var first = Refuse(layout.Base, layout.IgnoredPaths[0]);
            return first with { Detail = $"{first.Detail}: {error.Message}" };
        }
    }

    /// <summary>作業木の無視対象を安全に省けない場合の利用者向け診断</summary>
    /// <param name="root">表示する相対 path の基点</param>
    /// <param name="path">再生成の根拠がない無視対象の絶対 path</param>
    /// <returns>対象と対処を含む入力の失敗</returns>
    private static ReferenceFailure Refuse(string root, string path) =>
        new(
            "inputs",
            $"Git の無視対象 '{Path.GetRelativePath(root, path)}' を元の隔離 build の生成物と確認できない。秘密でない fixture は無視対象から外し、build とテストが読まない無視対象は --omit-ignored で宣言し、不要な無視対象や --output は root の外へ移すか、必要な入力だけを含む作業木でやり直す"
        );

    /// <summary>隔離した build が評価した領域内の生成先</summary>
    /// <param name="workspace">隔離した build の元となる directory</param>
    /// <param name="binlog">隔離した build の評価を持つ binlog</param>
    /// <returns>作業領域内の生成先の絶対 path の集合</returns>
    /// <exception cref="InvalidOperationException">評価の記録が欠けたか曖昧な binlog</exception>
    internal static HashSet<string> EvaluatedOutputs(string workspace, string binlog)
    {
        var outputs = new HashSet<string>(StringComparer.Ordinal);
        var projects = new Dictionary<int, string?>();
        var finished = new HashSet<int>();
        string? unreadable = null;
        string? ambiguous = null;
        // 評価に要らない全 event の展開と木の構築を binlog ごとに伴うため BinaryLog.ReadBuild による読み取りは不採用
        var reader = new BinLogReader
        {
            EventFilter = static metadata =>
                metadata.RecordKind is BinaryLogRecordKind.ProjectEvaluationStarted or BinaryLogRecordKind.ProjectEvaluationFinished,
        };
        reader.OnException += error => unreadable ??= error.Message;
        reader.RecoverableReadError += error => unreadable ??= error.GetFormattedMessage();
        reader.StatusEventRaised += (_, status) =>
        {
            switch (status)
            {
                case ProjectEvaluationStartedEventArgs { BuildEventContext: { } context } started:
                    if (!projects.TryAdd(context.EvaluationId, started.ProjectFile))
                    {
                        ambiguous ??= $"評価 {context.EvaluationId} の開始が重複";
                    }
                    break;
                case ProjectEvaluationFinishedEventArgs { BuildEventContext: { } context } evaluation:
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
        };
        reader.Replay(binlog);

        // BinLogReader は終端の無い binlog や読めない記録でも例外を投げずに読み終えるため戻り値だけの信頼は不可
        if (reader.HasEncounteredTruncation)
        {
            throw new InvalidOperationException("binlog が終端の記録の前で切れている");
        }

        if ((unreadable ?? ambiguous) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        return outputs;
    }

    /// <summary>一件の評価の property から生成先の値を追加</summary>
    /// <param name="workspace">隔離した build の作業領域</param>
    /// <param name="project">評価した作業領域の project の絶対 path</param>
    /// <param name="properties">評価の終わりに記録した property</param>
    /// <param name="outputs">作業領域内の生成先を追加する集合</param>
    /// <returns>生成先を一意に読めない理由か不在</returns>
    private static string? AddOutputs(string workspace, string project, IEnumerable properties, HashSet<string> outputs)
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
                var path = WorkspacePaths.Trimmed(Path.GetFullPath(value.Replace('\\', Path.DirectorySeparatorChar), directory));
                if (WorkspacePaths.Contains(workspace, path))
                {
                    outputs.Add(path);
                }
            }
        }

        return null;
    }

    /// <summary>基準経路が指定の出力先に書く既知の file の特定</summary>
    /// <param name="output">利用者が指定した報告の出力 directory</param>
    /// <returns>directory 全体の省略を許さない file の絶対 path の集合</returns>
    private static HashSet<string> NativeArtifacts(string output)
    {
        var reference = Path.Combine(Path.GetFullPath(output), "reference");
        return new HashSet<string>(StringComparer.Ordinal)
        {
            Path.Combine(reference, "candidates.json"),
            Path.Combine(reference, "result.json"),
            Path.Combine(reference, "evidence", "baseline", "build.binlog"),
            Path.Combine(reference, "evidence", "mutant", "build.binlog"),
            Path.Combine(reference, "evidence", "baseline", "results", "results.trx"),
            Path.Combine(reference, "evidence", "mutant", "results", "results.trx"),
        };
    }

    /// <summary>生成の根拠がない無視対象の検出。省略を宣言した無視対象は収集の時点で除き、directory の中身は一件ずつ宣言と照合</summary>
    /// <param name="workspace">隔離した作業領域の基点</param>
    /// <param name="original">link でない親 directory の下の、省略を宣言していない無視対象</param>
    /// <param name="copy">作業領域で無視対象に対応する path</param>
    /// <param name="outputs">隔離した build が評価した生成先</param>
    /// <param name="reports">基準経路が出力する既知の報告 file</param>
    /// <param name="omissions">再生成の根拠なしに省くと利用者が宣言した無視対象</param>
    /// <returns>再生成の根拠がない最初の path か不在</returns>
    private static string? Unproven(
        string workspace,
        string original,
        string copy,
        HashSet<string> outputs,
        HashSet<string> reports,
        IgnoredOmissions omissions
    )
    {
        var kind = File.GetAttributes(original) & Kind;
        var inOutput = outputs.Any(output => WorkspacePaths.Contains(output, copy));
        if (kind == 0)
        {
            return reports.Contains(original) || (inOutput && Matches(workspace, copy, kind)) ? null : original;
        }

        if (kind != FileAttributes.Directory
            || !(omissions.Reaches(original) || MayContainOutputs(workspace, original, copy, inOutput, outputs, reports)))
        {
            return original;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(original))
        {
            if (!omissions.Omits(entry) && Unproven(workspace, entry, Path.Join(copy, Path.GetFileName(entry)), outputs, reports, omissions) is { } unproven)
            {
                return unproven;
            }
        }

        return null;
    }

    /// <summary>無視された directory を開く前の生成先の根拠</summary>
    /// <param name="workspace">隔離した作業領域の基点</param>
    /// <param name="original">無視された directory の絶対 path</param>
    /// <param name="copy">隔離した作業領域で対応する path</param>
    /// <param name="inOutput">対応する path が生成先の中か</param>
    /// <param name="outputs">隔離した build が評価した生成先</param>
    /// <param name="reports">基準経路が出力する既知の報告 file</param>
    /// <returns>既知の出力が存在しうる directory なら真</returns>
    private static bool MayContainOutputs(
        string workspace,
        string original,
        string copy,
        bool inOutput,
        HashSet<string> outputs,
        HashSet<string> reports
    ) =>
        reports.Any(report => report != original && WorkspacePaths.Contains(original, report))
        || ((inOutput || outputs.Any(output => WorkspacePaths.Contains(copy, output)))
            && Matches(workspace, copy, FileAttributes.Directory));

    /// <summary>隔離した作業領域で link を辿らずに得た同種の path の有無</summary>
    /// <param name="workspace">対応する path の基点</param>
    /// <param name="path">確認する絶対 path</param>
    /// <param name="kind">directory か通常の file かを表す属性</param>
    /// <returns>実在する link でない同種の path なら真</returns>
    private static bool Matches(string workspace, string path, FileAttributes kind)
    {
        try
        {
            return PlainAncestors(workspace, Path.GetDirectoryName(path)!) && (File.GetAttributes(path) & Kind) == kind;
        }
        catch (Exception error) when (error is DirectoryNotFoundException or FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>基点から親 directory までの全区間を link なしで辿れるかの確認</summary>
    /// <param name="root">作業木か隔離した作業領域の基点</param>
    /// <param name="parent">調べる path の親 directory</param>
    /// <returns>基点を含め全区間が通常の directory なら真</returns>
    private static bool PlainAncestors(string root, string parent) =>
        (parent == root || (WorkspacePaths.Contains(root, parent) && PlainAncestors(root, Path.GetDirectoryName(parent)!)))
        && (File.GetAttributes(parent) & Kind) == FileAttributes.Directory;
}
