using System.Security.Cryptography;
using System.Text;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>原本から作業領域を写し直し、写した文書だけに変異を当てて戻す操作の検査</summary>
public sealed class ReferenceWorkspacesApplyFacts
{
    /// <summary>変異させる文書の内容</summary>
    private const string Original = "class Real { int F() => 1 + 2; }";

    /// <summary>写し直しは前の build が残した file を消し、原本の file と相対の link を作り直すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Materializing_again_drops_leftovers_and_recreates_files_and_links()
    {
        using var scratch = new Scratch();
        var workspaces = new ReferenceWorkspaces();
        _ = workspaces.Materialize(scratch.Layout);
        await File.WriteAllTextAsync(
            Path.Combine(scratch.Layout.Workspace, "src", "obj.dll"),
            "left by a build"
        );
        await File.WriteAllTextAsync(
            Path.Combine(scratch.Layout.Workspace, "src", "Real.cs"),
            "edited by a build"
        );

        await Assert.That(workspaces.Materialize(scratch.Layout).IsFailed(out _, out _)).IsFalse();

        var workspace = scratch.Layout.Workspace;
        await Assert
            .That(Directory.EnumerateFileSystemEntries(workspace, "*", SearchOption.AllDirectories))
            .IsEquivalentTo([
                Path.Combine(workspace, "src"),
                Path.Combine(workspace, "src", "Real.cs"),
                Path.Combine(workspace, "src", "Alias.cs"),
            ]);
        await Assert
            .That(await File.ReadAllTextAsync(Path.Combine(workspace, "src", "Real.cs")))
            .IsEqualTo(Original);
        await Assert
            .That(new FileInfo(Path.Combine(workspace, "src", "Alias.cs")).LinkTarget)
            .IsEqualTo("Real.cs");
    }

    /// <summary>編集と文書の識別を持ち、作業領域へ写した通常の file で、内容が列挙時と同じ文書だけに変異を当てること</summary>
    /// <param name="shape">変異の形</param>
    /// <param name="applied">当てるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("applicable", true)]
    [Arguments("unrepresentable", false)]
    [Arguments("unidentified", false)]
    [Arguments("not-copied", false)]
    [Arguments("changed", false)]
    public async Task Only_an_identified_edit_of_a_copied_unchanged_document_is_applied(
        string shape,
        bool applied
    )
    {
        using var scratch = new Scratch();
        var workspaces = new ReferenceWorkspaces();
        _ = workspaces.Materialize(scratch.Layout);
        var document = Path.Combine(
            scratch.Layout.Workspace,
            "src",
            shape == "not-copied" ? "Alias.cs" : "Real.cs"
        );
        var sha256 = Convert.ToHexStringLower(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(shape == "changed" ? "class Real { }" : Original)
            )
        );
        var span = new SourceSpan(1, 25, 1, 30);
        var patch = new ReferencePatch(
            Original.IndexOf("1 + 2", StringComparison.Ordinal),
            5,
            "1 - 2",
            "",
            span,
            span
        );
        var mutant = new ReferenceMutant(
            null,
            "BinaryOperatorMutator",
            "src/Real.cs",
            document,
            shape == "unidentified" ? null : sha256,
            span,
            "1 + 2",
            "1 - 2",
            null,
            shape == "unrepresentable"
                ? new ReferenceEdit(null, "trivia")
                : new ReferenceEdit(patch, null)
        );

        var result = workspaces.Apply(scratch.Layout, mutant);

        await Assert.That(result.IsFailed(out var failed, out _)).IsEqualTo(!applied);
        await Assert
            .That(await File.ReadAllTextAsync(document))
            .IsEqualTo(applied ? Original.Replace("1 + 2", "1 - 2") : Original);
        if (shape == "unrepresentable")
        {
            await Assert.That(failed.Failure.Detail).IsEqualTo("trivia");
        }
    }

    /// <summary>当てた変異を戻すと、作業領域の文書は原本の内容に戻ること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Restoring_puts_the_original_content_back()
    {
        using var scratch = new Scratch();
        var workspaces = new ReferenceWorkspaces();
        _ = workspaces.Materialize(scratch.Layout);
        var document = Path.Combine(scratch.Layout.Workspace, "src", "Real.cs");
        await File.WriteAllTextAsync(document, "class Real { int F() => 1 - 2; }");

        await Assert.That(workspaces.Restore(scratch.Layout, document)).IsNull();
        await Assert.That(await File.ReadAllTextAsync(document)).IsEqualTo(Original);
    }

    /// <summary>`src/Real.cs` と、それを指す相対の link `src/Alias.cs` を原本に持つ一時の配置</summary>
    private sealed class Scratch : IDisposable
    {
        /// <summary>作業 directory</summary>
        private readonly string root = Directory
            .CreateTempSubdirectory("reference-apply-")
            .FullName;

        /// <summary>原本を作る</summary>
        public Scratch()
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(Path.Combine(source, "src"));
            File.WriteAllText(Path.Combine(source, "src", "Real.cs"), Original);
            File.CreateSymbolicLink(Path.Combine(source, "src", "Alias.cs"), "Real.cs");
            Layout = new ReferenceLayout(
                root,
                source,
                Path.Combine(root, "workspace"),
                "/repo",
                ["/repo"],
                [Path.Combine("src", "Real.cs")],
                [Path.Combine("src", "Alias.cs")]
            );
        }

        /// <summary>原本の file と link を持つ配置</summary>
        public ReferenceLayout Layout { get; }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}
