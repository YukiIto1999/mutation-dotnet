using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>基準経路で複写しなかった Git の無視対象のうち build とテストの入力でありうるものの検出</summary>
/// <remarks>
/// build の生成先と道具の出力先は clean と clone で失われる場所なので中の file を一件ずつ確かめずに省略
/// 一件ずつの再生成を求めるとテストの結果・別の構成の生成物・消した project の残りがある普通の作業木は全て拒否の対象
/// </remarks>
internal static partial class IgnoredInputs
{
    /// <summary>診断に並べる path の上限</summary>
    private const int Shown = 10;

    /// <summary>省いた無視対象が全て build の生成先か道具の出力先か利用者が省略を宣言した path かの確認</summary>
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
            // Git による無視対象だけの directory とその中の directory の列挙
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

    /// <summary>
    /// build の生成先でも道具の出力先でもない無視対象の検出
    /// 省略を宣言した無視対象は収集の時点で除外
    /// </summary>
    /// <remarks>
    /// 無視された directory を開くのはその中に省ける path がありうる場合に限定
    /// link は辿る対象から除外
    /// </remarks>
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

    /// <summary>path を含む directory の列(path 自身は除外)</summary>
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

    /// <summary>この走行の報告の出力先か既定の名前の出力先かの判定</summary>
    private static bool IsToolOutput(ReferenceLayout layout, string path) =>
        (layout.OutputRoot is { } root && WorkspacePaths.Contains(root, path))
        || Path.GetFileName(path) == RunLayout.DefaultDirectory;

    /// <summary>
    /// SDK が project の directory に作る既定の名前の生成先かどうかの判定
    /// この build が評価していない project と構成のものも該当
    /// </summary>
    private static bool IsProjectOutput(string path) =>
        Path.GetFileName(path) is "bin" or "obj" or "TestResults"
        && Path.GetDirectoryName(path) is { } parent
        && IsProjectDirectory(parent);

    /// <summary>directory が project の file を持つか消した project の restore の記録を持つかの判定</summary>
    private static bool IsProjectDirectory(string directory) =>
        Directory.EnumerateFiles(directory, "*.*proj").Any()
        || File.Exists(Path.Combine(directory, "obj", "project.assets.json"));
}
