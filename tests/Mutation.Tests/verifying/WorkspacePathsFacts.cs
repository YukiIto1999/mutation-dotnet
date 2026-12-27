using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>作業領域の path の link の解決と、root の外の祖先が暗黙に読む build 入力の照合の検査</summary>
public sealed class WorkspacePathsFacts
{
    /// <summary>link を辿った先の実在の path を返し、循環する link は解けないとすること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Links_resolve_to_their_targets_and_cycles_do_not_resolve()
    {
        var root = WorkspacePaths.Real(
            Directory.CreateTempSubdirectory("workspace-paths").FullName
        )!;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "real"));
            await File.WriteAllTextAsync(Path.Combine(root, "real", "File.cs"), "x");
            Directory.CreateSymbolicLink(Path.Combine(root, "alias"), "real");
            File.CreateSymbolicLink(Path.Combine(root, "x"), "y");
            File.CreateSymbolicLink(Path.Combine(root, "y"), "x");

            await Assert
                .That(WorkspacePaths.Real(Path.Combine(root, "alias", "File.cs")))
                .IsEqualTo(Path.Combine(root, "real", "File.cs"));
            await Assert
                .That(WorkspacePaths.RealPending(Path.Combine(root, "alias", "new")))
                .IsEqualTo(Path.Combine(root, "real", "new"));
            await Assert
                .That(WorkspacePaths.IsPlain(Path.Combine(root, "real", "File.cs")))
                .IsTrue();
            await Assert
                .That(WorkspacePaths.IsPlain(Path.Combine(root, "alias", "File.cs")))
                .IsFalse();
            await Assert.That(WorkspacePaths.Real(Path.Combine(root, "x"))).IsNull();
            await Assert
                .That(WorkspacePaths.Real(Path.Combine(root, "real", "Missing.cs")))
                .IsNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>file system の root は末尾の区切りを残したまま扱い、全ての path を含むとすること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_file_system_root_keeps_its_separator_and_contains_every_path()
    {
        var directory = AppContext.BaseDirectory;
        var root = Path.GetPathRoot(directory)!;

        await Assert.That(WorkspacePaths.Trimmed(root)).IsEqualTo(root);
        await Assert
            .That(WorkspacePaths.Trimmed(directory))
            .IsEqualTo(directory.TrimEnd(Path.DirectorySeparatorChar));
        await Assert.That(WorkspacePaths.Contains(root, directory)).IsTrue();
    }

    /// <summary>root の祖先と作業 directory の祖先が読む build 入力が違えば、違う file だけを挙げて拒むこと</summary>
    /// <param name="scratchParent">作業 directory を置く、一時 directory の下の directory</param>
    /// <param name="differing">挙げる file の一時 directory からの相対 path。一致すれば空</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("a", "")]
    [Arguments("b", "a/Directory.Build.props, b/global.json")]
    public async Task Differing_ancestor_build_inputs_are_listed(
        string scratchParent,
        string differing
    )
    {
        var root = Directory.CreateTempSubdirectory("workspace-ancestors").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "root"));
            Directory.CreateDirectory(Path.Combine(root, "b"));
            await File.WriteAllTextAsync(
                Path.Combine(root, "Directory.Packages.props"),
                "<Project />"
            );
            await File.WriteAllTextAsync(
                Path.Combine(root, "a", "Directory.Build.props"),
                "<Project />"
            );
            await File.WriteAllTextAsync(Path.Combine(root, "b", "global.json"), "{}");

            var mismatch = WorkspacePaths.AncestorInputMismatch(
                [Path.Combine(root, "a", "root")],
                Path.Combine(root, scratchParent, "scratch")
            );

            if (differing.Length == 0)
            {
                await Assert.That(mismatch).IsNull();
            }
            else
            {
                await Assert.That(mismatch!.Stage).IsEqualTo("roots");
                await Assert
                    .That(mismatch.Detail)
                    .EndsWith(
                        string.Join(
                            ", ",
                            differing.Split(", ").Select(file => Path.Combine(root, file))
                        )
                    );
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
