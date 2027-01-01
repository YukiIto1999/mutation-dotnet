using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>root 群から原本の directory への一度だけの複写</summary>
/// <remarks>
/// 元の作業木が走行中に変わっても元と変異の build が同じ入力を写すように原本を一度だけ作成
/// root の中の別の作業木と submodule は build が読む file を持つのでその作業木の Git に列挙させて同じ規則で複写
/// root の中の directory が link の場合は辿らずに拒否
/// link の file で写すのは同じ root の中を指す相対の link だけ
/// 無視対象は複写せず入力でありうるかを build の後に確かめるための path だけを保持
/// </remarks>
internal sealed class SourceSnapshot
{
    /// <summary>file の列が空の作業領域の配置</summary>
    private readonly ReferenceLayout layout;

    /// <summary>複写した file を配置の基点から示す相対 path</summary>
    private readonly List<string> files = [];

    /// <summary>作る link の相対 path (起点は配置の基点) と指す先</summary>
    private readonly List<(string Relative, string Target)> links = [];

    /// <summary>照合する無視対象の絶対 path</summary>
    private readonly List<string> ignored = [];

    /// <summary>root までの全ての構成要素が link でないと確かめた directory</summary>
    private readonly HashSet<string> plain;

    /// <summary>複写の状態の初期化</summary>
    private SourceSnapshot(ReferenceLayout layout)
    {
        this.layout = layout;
        plain = new HashSet<string>(layout.Roots, StringComparer.Ordinal);
    }

    /// <summary>root 群の file の原本への複写</summary>
    /// <param name="layout">file の列が空の作業領域の配置</param>
    /// <returns>複写した file と link に省略した無視対象を添えた配置か失敗</returns>
    public static Result<ReferenceLayout, ReferenceFailure> Copy(ReferenceLayout layout)
    {
        var snapshot = new SourceSnapshot(layout);
        try
        {
            foreach (var root in layout.Roots)
            {
                if (snapshot.Gather(root, root) is { } failed)
                {
                    return Result.Failed(failed);
                }
            }

            foreach (var (relative, target) in snapshot.links)
            {
                File.CreateSymbolicLink(snapshot.Place(relative), target);
            }

            return Result.Succeeded(
                layout with
                {
                    Files = snapshot.files,
                    Links = [.. snapshot.links.Select(link => link.Relative)],
                    IgnoredPaths = snapshot.ignored,
                }
            );
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Result.Failed(new ReferenceFailure("copy", error.Message));
        }
    }

    /// <summary>一つの作業木の file の複写と無視対象の収集</summary>
    /// <param name="root">作業木を含む複写元の root</param>
    /// <param name="worktree">root か root の中の作業木の絶対 path</param>
    /// <returns>写せない理由か不在</returns>
    private ReferenceFailure? Gather(string root, string worktree)
    {
        if (GitFiles.List(worktree, layout.OutputRoot).IsFailed(out var failed, out var entries))
        {
            return failed.Failure;
        }

        foreach (var entry in entries.Files)
        {
            if (
                Classify(root, WorkspacePaths.Trimmed(Path.GetFullPath(entry, worktree))) is
                { } refused
            )
            {
                return refused;
            }
        }

        return GatherIgnored(worktree, entries.Ignored);
    }

    /// <summary>複写を省いた Git の無視対象のうち利用者が省略を宣言していないものの照合用の収集</summary>
    /// <param name="worktree">無視対象を列挙した作業木</param>
    /// <param name="entries">Git が示した作業木相対の無視 path</param>
    /// <returns>作業木の外を示したときの失敗か不在</returns>
    private ReferenceFailure? GatherIgnored(string worktree, string[] entries)
    {
        foreach (var entry in entries)
        {
            var path = WorkspacePaths.Trimmed(Path.GetFullPath(entry, worktree));
            if (path == worktree || !WorkspacePaths.Contains(worktree, path))
            {
                return new ReferenceFailure(
                    "inputs",
                    $"Git が作業木 {worktree} の外の無視 path を返した: {entry}"
                );
            }

            if (!layout.Omissions.Omits(path))
            {
                ignored.Add(path);
            }
        }

        return null;
    }

    /// <summary>git が示した一件の検査と通常の file の複写・link の記録・別の作業木の収集</summary>
    /// <param name="root">一件を含む複写元の root</param>
    /// <param name="source">git が示した一件の絶対 path</param>
    /// <returns>写せない理由か不在</returns>
    private ReferenceFailure? Classify(string root, string source)
    {
        if (
            !WorkspacePaths.Contains(root, source) || !IsPlain(root, Path.GetDirectoryName(source)!)
        )
        {
            return Refused($"{source} は root {root} の外か、link の directory を通る");
        }

        var info = new FileInfo(source);
        if (info.LinkTarget is { } target)
        {
            if (
                Path.IsPathRooted(target)
                || !WorkspacePaths.Contains(root, Path.GetFullPath(target, info.DirectoryName!))
            )
            {
                return Refused($"link {source} が root の外か絶対 path の {target} を指す");
            }

            links.Add((Path.GetRelativePath(layout.Base, source), target));
            return null;
        }

        if (Directory.Exists(source))
        {
            return GatherNested(root, source);
        }

        // 作業木から消した追跡中の file は作業木の内容どおり複写の対象外
        if (info.Exists)
        {
            var relative = Path.GetRelativePath(layout.Base, source);
            File.Copy(source, Place(relative));
            files.Add(relative);
        }

        return null;
    }

    /// <summary>
    /// root の中の別の作業木か submodule の収集
    /// 取得していない submodule は空なので複写なし
    /// </summary>
    private ReferenceFailure? GatherNested(string root, string directory)
    {
        if (Path.Exists(Path.Combine(directory, ".git")))
        {
            return Gather(root, directory);
        }

        return Directory.EnumerateFileSystemEntries(directory).Any()
            ? Refused(
                $"{directory} は submodule として追跡されているが、Git の作業木でないので file を列挙できない"
            )
            : null;
    }

    /// <summary>原本の中の path(置く directory も作成)</summary>
    private string Place(string relative)
    {
        var destination = Path.Combine(layout.Source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        return destination;
    }

    /// <summary>
    /// root から directory までの全ての directory が link でないかの確認
    /// 確かめた directory の記憶
    /// </summary>
    private bool IsPlain(string root, string directory)
    {
        if (plain.Contains(directory))
        {
            return true;
        }

        if (
            !IsPlain(root, Path.GetDirectoryName(directory)!)
            || new DirectoryInfo(directory).LinkTarget is not null
        )
        {
            return false;
        }

        plain.Add(directory);
        return true;
    }

    /// <summary>写さない理由</summary>
    private static ReferenceFailure Refused(string reason) => new("copy", reason);
}
