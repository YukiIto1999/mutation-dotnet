using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>写す root の決定と root と project と作業 directory が隔離に使える配置かの検査</summary>
internal static class ReferenceRoots
{
    /// <summary>root の既定値の解決と root と project の path の検査</summary>
    /// <remarks>
    /// 既定の root は各 project を含む git の作業木の root
    /// 別の root の中にある作業木は外側の root に含める対象
    /// </remarks>
    public static Result<string[], ReferenceFailure> ResolveRoots(
        IReadOnlyList<string> roots,
        IReadOnlyList<string> projects
    )
    {
        string[] requested = [.. roots.Select(Path.GetFullPath)];
        if (requested.Length == 0)
        {
            var worktrees = new List<string>();
            foreach (var project in projects)
            {
                var top = GitFiles.TopLevel(Path.GetDirectoryName(Path.GetFullPath(project))!);
                if (top.IsFailed(out var failed, out var worktree))
                {
                    return failed;
                }

                worktrees.Add(WorkspacePaths.Trimmed(worktree));
            }

            requested =
            [
                .. worktrees.Where(worktree =>
                    !worktrees.Any(other =>
                        other != worktree && WorkspacePaths.Contains(other, worktree)
                    )
                ),
            ];
        }

        var plain = requested
            .Select(WorkspacePaths.Trimmed)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return RootProblem(plain, projects) is { } problem
            ? Result.Failed(new ReferenceFailure("roots", problem))
            : Result.Succeeded(plain);
    }

    /// <summary>作業 directory が使えない理由(使えれば不在)</summary>
    public static ReferenceFailure? ScratchProblem(string directory, IReadOnlyList<string> roots)
    {
        if (Directory.Exists(directory) || File.Exists(directory))
        {
            return new ReferenceFailure(
                "workspace",
                $"作業 directory {directory} が既にある。基準経路は自分で作った directory だけを使い、消す"
            );
        }

        var overlapped = roots.FirstOrDefault(root =>
            WorkspacePaths.Contains(root, directory) || WorkspacePaths.Contains(directory, root)
        );
        return overlapped is not null
            ? new ReferenceFailure(
                "workspace",
                $"作業 directory {directory} が root {overlapped} と重なる"
            )
            : AncestorInputs.Mismatch(roots, directory);
    }

    /// <summary>root 群に共通する最も深い祖先 directory(root が一つならその root)</summary>
    public static string CommonAncestor(string[] roots)
    {
        var common = roots[0];
        while (
            !roots.All(root => WorkspacePaths.Contains(common, root))
            && Path.GetDirectoryName(common) is { } parent
        )
        {
            common = parent;
        }

        return common;
    }

    /// <summary>root と project の path が使えない理由(使えれば不在)</summary>
    private static string? RootProblem(IReadOnlyList<string> roots, IReadOnlyList<string> projects)
    {
        if (
            roots.FirstOrDefault(root =>
                !Directory.Exists(root) || !WorkspacePaths.IsPlain(root)
            ) is
            { } bad
        )
        {
            return $"root {bad} が存在しないか symbolic link を含む。link を解いた path を渡す";
        }

        if (
            roots.FirstOrDefault(root =>
                roots.Any(other => other != root && WorkspacePaths.Contains(other, root))
            ) is
            { } nested
        )
        {
            return $"root {nested} が別の root の中にある";
        }

        var outside = projects.FirstOrDefault(project =>
            !WorkspacePaths.IsPlain(project)
            || !roots.Any(root => WorkspacePaths.Contains(root, Path.GetFullPath(project)))
        );
        return outside is null
            ? null
            : $"project {outside} が存在しないか、symbolic link を含むか、どの root の中にも無い";
    }
}
