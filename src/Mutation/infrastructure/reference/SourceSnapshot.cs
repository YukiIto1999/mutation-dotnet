using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>root 群から原本の directory への一度だけの複写</summary>
/// <remarks>
/// 元の作業木が走行中に変わっても、元と変異の build が同じ入力を写すよう、原本は一度だけ作る。
/// root の中の directory が link の場合と submodule は辿らずに拒み、link の file は同じ root の中を指す相対の link だけを写す
/// 無視対象は複写せず、入力でありうるかを build の後に確かめるための path だけを保持
/// </remarks>
internal static class SourceSnapshot
{
    /// <summary>root 群の file の原本への複写</summary>
    /// <param name="layout">file の列が空の作業領域の配置</param>
    /// <returns>複写した file と link に省略した無視対象を添えた配置か失敗</returns>
    public static Result<ReferenceLayout, ReferenceFailure> Copy(ReferenceLayout layout)
    {
        var files = new List<string>();
        var links = new List<(string Relative, string Target)>();
        var ignored = new List<string>();
        foreach (var root in layout.Roots)
        {
            var listed = GitFiles.List(root, layout.OutputRoot);
            if (listed.IsFailed(out var failed, out var entries))
            {
                return failed;
            }

            var verified = new HashSet<string>(StringComparer.Ordinal) { root };
            foreach (var entry in entries.Files)
            {
                if (Classify(root, entry, verified, layout, files, links) is { } problem)
                {
                    return Result.Failed(new ReferenceFailure("copy", problem));
                }
            }

            if (GatherIgnored(root, entries.Ignored, layout.Omissions, ignored) is { } invalid)
            {
                return Result.Failed(invalid);
            }
        }

        try
        {
            foreach (var (relative, target) in links)
            {
                var destination = Path.Combine(layout.Source, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.CreateSymbolicLink(destination, target);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Result.Failed(new ReferenceFailure("copy", error.Message));
        }

        return Result.Succeeded(layout with { Files = files, Links = [.. links.Select(link => link.Relative)], IgnoredPaths = ignored });
    }

    /// <summary>複写を省いた Git の無視対象のうち利用者が省略を宣言していないものの照合用の収集</summary>
    /// <param name="root">複写対象とした Git の作業領域の基点</param>
    /// <param name="entries">Git が示した root 相対の無視 path</param>
    /// <param name="omissions">根拠を確かめずに省くと利用者が宣言した無視対象</param>
    /// <param name="ignored">照合する絶対 path の追加先</param>
    /// <returns>root の外を示したときの失敗か不在</returns>
    private static ReferenceFailure? GatherIgnored(string root, string[] entries, IgnoredOmissions omissions, List<string> ignored)
    {
        foreach (var entry in entries)
        {
            var path = WorkspacePaths.Trimmed(Path.GetFullPath(entry, root));
            if (path == root || !WorkspacePaths.Contains(root, path))
            {
                return new ReferenceFailure("inputs", $"Git が root {root} の外の無視 path を返した: {entry}");
            }

            if (!omissions.Omits(path))
            {
                ignored.Add(path);
            }
        }

        return null;
    }

    /// <summary>git が示した一件の検査と、通常の file の複写か link の記録。拒む理由があれば返す</summary>
    private static string? Classify(
        string root,
        string entry,
        HashSet<string> verified,
        ReferenceLayout layout,
        List<string> files,
        List<(string Relative, string Target)> links
    )
    {
        var source = Path.GetFullPath(Path.Combine(root, entry));
        if (!WorkspacePaths.Contains(root, source) || !PlainDirectory(root, Path.GetDirectoryName(source)!, verified))
        {
            return $"{entry} は root {root} の外か、link の directory を通る";
        }

        var relative = Path.GetRelativePath(layout.Base, source);
        var info = new FileInfo(source);
        if (info.LinkTarget is { } target)
        {
            var resolved = Path.GetFullPath(target, Path.GetDirectoryName(source)!);
            if (Path.IsPathRooted(target) || !WorkspacePaths.Contains(root, resolved))
            {
                return $"link {entry} が root の外か絶対 path の {target} を指す";
            }

            links.Add((relative, target));
            return null;
        }

        if (Directory.Exists(source))
        {
            return $"{entry} は submodule か directory で、基準経路は写さない";
        }

        if (!info.Exists)
        {
            // 作業木から消した追跡中の file は、作業木の内容どおり写さない
            return null;
        }

        try
        {
            var destination = Path.Combine(layout.Source, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
            files.Add(relative);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"{entry} を写せない: {error.Message}";
        }
    }

    /// <summary>root から directory までの全ての directory が link でないか。確かめた directory を覚える</summary>
    private static bool PlainDirectory(string root, string directory, HashSet<string> verified)
    {
        if (verified.Contains(directory))
        {
            return true;
        }

        if (!WorkspacePaths.Contains(root, directory) || Path.GetDirectoryName(directory) is not { } parent)
        {
            return false;
        }

        if (!PlainDirectory(root, parent, verified) || new DirectoryInfo(directory).LinkTarget is not null)
        {
            return false;
        }

        verified.Add(directory);
        return true;
    }
}
