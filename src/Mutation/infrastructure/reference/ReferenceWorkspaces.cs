using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>元の root 群を、相対の位置関係を保ったまま隔離した作業 directory へ写す adapter</summary>
/// <remarks>
/// root と project の path は symbolic link を含んではならず、作業 directory は root と重なってはならない。
/// root の外の祖先 directory が暗黙に読む build 入力は、元と作業領域で同じ file でなければ拒む。
/// 複写は root と、その中の別の作業木と submodule の git が示す file に限り、link は同じ root の中を指す相対の link だけを link のまま写す。
/// 無視対象に入力でありうるものが無いことは、build の生成先が分かる元の隔離 build の後に確かめる
/// </remarks>
public sealed partial class ReferenceWorkspaces : IReferenceWorkspaces
{
    /// <inheritdoc />
    public Result<ReferenceLayout, ReferenceFailure> Prepare(
        IReadOnlyList<string> roots,
        string? scratch,
        IReadOnlyList<string> projects,
        IgnoredOmissions omissions,
        string output
    )
    {
        var resolved = ResolveRoots(roots, projects);
        if (resolved.IsFailed(out var failed, out var plainRoots))
        {
            return failed;
        }

        var directory = WorkspacePaths.RealPending(
            scratch ?? Path.Combine(Path.GetTempPath(), $"mutation-reference-{Guid.NewGuid():N}")
        );
        if (directory is null)
        {
            return Result.Failed(
                new ReferenceFailure("workspace", "作業 directory の祖先を解決できない")
            );
        }

        if (ScratchProblem(directory, plainRoots) is { } problem)
        {
            return Result.Failed(problem);
        }

        Directory.CreateDirectory(directory);
        var layout = new ReferenceLayout(
            directory,
            Path.Combine(directory, "source"),
            Path.Combine(directory, "workspace"),
            CommonAncestor(plainRoots),
            plainRoots,
            [],
            []
        )
        {
            Omissions = omissions,
            OutputRoot =
                WorkspacePaths.RealPending(output) is { } root
                && !projects.Any(project => WorkspacePaths.Contains(root, project))
                    ? root
                    : null,
        };
        var copied = SourceSnapshot.Copy(layout);
        if (copied.IsFailed(out _, out _))
        {
            Remove(layout);
        }

        return copied;
    }

    /// <inheritdoc />
    public Result<ReferenceLayout, ReferenceFailure> Materialize(ReferenceLayout layout)
    {
        try
        {
            TestLeftovers.Discard(layout.Workspace);
            foreach (var file in layout.Files)
            {
                var destination = Path.Combine(layout.Workspace, file);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(layout.Source, file), destination);
            }

            foreach (var link in layout.Links)
            {
                var destination = Path.Combine(layout.Workspace, link);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.CreateSymbolicLink(
                    destination,
                    new FileInfo(Path.Combine(layout.Source, link)).LinkTarget!
                );
            }

            return Result.Succeeded(layout);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Result.Failed(new ReferenceFailure("materialize", error.Message));
        }
    }

    /// <inheritdoc />
    public ReferenceFailure? CheckIgnoredInputs(ReferenceLayout layout, string binlog) =>
        IgnoredInputs.Check(layout, binlog);

    /// <inheritdoc />
    public Result<ReferenceLayout, ReferenceFailure> Apply(
        ReferenceLayout layout,
        ReferenceMutant mutant
    )
    {
        if (mutant.Edit.Patch is not { } patch || mutant.DocumentSha256 is not { } sha256)
        {
            return Result.Failed(
                new ReferenceFailure("apply", mutant.Edit.Unrepresentable ?? "文書の識別が無い")
            );
        }

        var path = Path.GetFullPath(mutant.DocumentPath);
        if (!layout.WorkspaceFiles.Contains(path))
        {
            return Result.Failed(
                new ReferenceFailure("apply", $"{path} は作業領域へ写した通常の file ではない")
            );
        }

        try
        {
            if (
                SourcePatches
                    .Apply(File.ReadAllBytes(path), sha256, patch)
                    .IsFailed(out var failed, out var mutated)
            )
            {
                return failed;
            }

            File.WriteAllBytes(path, mutated);
            return Result.Succeeded(layout);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Result.Failed(new ReferenceFailure("apply", error.Message));
        }
    }

    /// <inheritdoc />
    public ReferenceFailure? Restore(ReferenceLayout layout, string document)
    {
        try
        {
            // 写し直しでなく内容を書き戻して更新時刻を進め、次の増分 build に戻した文書の再 compile を気づかせる
            File.WriteAllBytes(
                document,
                File.ReadAllBytes(
                    Path.Combine(layout.Source, Path.GetRelativePath(layout.Workspace, document))
                )
            );
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new ReferenceFailure("restore", error.Message);
        }
    }

    /// <inheritdoc />
    public void Remove(ReferenceLayout layout)
    {
        if (TestLeftovers.TryDiscard(layout.Scratch) is { } reason)
        {
            Console.Error.WriteLine($"作業 directory {layout.Scratch} を消せなかった: {reason}");
        }
    }

    /// <summary>root の既定値の解決と、root と project の path の検査</summary>
    /// <remarks>既定の root は各 project を含む git の作業木の root で、別の root の中にある作業木は外側の root に含める</remarks>
    private static Result<string[], ReferenceFailure> ResolveRoots(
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

    /// <summary>root と project の path が使えない理由。使えれば不在</summary>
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

    /// <summary>作業 directory が使えない理由。使えれば不在</summary>
    private static ReferenceFailure? ScratchProblem(string directory, IReadOnlyList<string> roots)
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
            : WorkspacePaths.AncestorInputMismatch(roots, directory);
    }

    /// <summary>root 群に共通する最も深い祖先 directory。root が一つならその root</summary>
    private static string CommonAncestor(string[] roots)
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
}
