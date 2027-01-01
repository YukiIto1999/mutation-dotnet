using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>元の root 群を相対の位置関係を保ったまま隔離した作業 directory へ写す adapter</summary>
/// <remarks>
/// root と project の path に symbolic link を含めることの禁止
/// 作業 directory と root の重なりの禁止
/// root の外の祖先 directory から build が暗黙に読む設定は元と作業領域で同じ file でなければ拒否
/// 複写の対象は root とその中の別の作業木と submodule の git が示す file だけ
/// link のまま写すのは同じ root の中を指す相対の link だけ
/// 無視対象に入力でありうるものが無いことの確認は build の生成先が分かる元の隔離 build の後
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
        var resolved = ReferenceRoots.ResolveRoots(roots, projects);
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

        if (ReferenceRoots.ScratchProblem(directory, plainRoots) is { } problem)
        {
            return Result.Failed(problem);
        }

        // 共有の一時 directory に置く source の写しを他の利用者に読ませないための制限
        OwnerOnlyDirectory.Create(directory);
        var layout = new ReferenceLayout(
            directory,
            Path.Combine(directory, "source"),
            Path.Combine(directory, "workspace"),
            ReferenceRoots.CommonAncestor(plainRoots),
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
            // 写し直しでなく内容を書き戻して更新時刻を進めるのは戻した文書に再 compile が必要だと次の増分 build に気づかせるため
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
}
