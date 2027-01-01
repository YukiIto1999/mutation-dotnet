using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>作業領域を用意するときの root と project と作業 directory の関係の検査</summary>
public sealed class ReferenceWorkspacesRootsFacts
{
    /// <summary>
    /// project が root の中に実在しなければ用意を拒むこと
    /// root が別の root の中にあるか link を通るか Git に丸ごと無視されていれば用意を拒むこと
    /// 作業 directory が既にあるか root と重なれば用意を拒むこと
    /// </summary>
    /// <param name="shape">root と project と作業 directory の形</param>
    /// <param name="stage">拒む段階</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("missing-project", "roots")]
    [Arguments("nested-roots", "roots")]
    [Arguments("linked-root", "roots")]
    [Arguments("ignored-root", "inputs")]
    [Arguments("existing-scratch", "workspace")]
    [Arguments("scratch-inside-root", "workspace")]
    public async Task Unusable_roots_projects_and_scratch_are_refused(string shape, string stage)
    {
        using var tree = new Tree();
        var repository = tree.Repository("a");
        var project = Path.Combine(repository, "Target", "Target.csproj");
        var scratch = Path.Combine(tree.Parent, "scratch");
        string[] roots = [repository];
        string[] projects = [project];
        switch (shape)
        {
            case "missing-project":
                projects = [Path.Combine(repository, "Target", "Missing.csproj")];
                break;
            case "nested-roots":
                roots = [repository, Path.Combine(repository, "Target")];
                break;
            case "linked-root":
                roots =
                [
                    Directory.CreateSymbolicLink(Path.Combine(tree.Parent, "alias"), "a").FullName,
                ];
                projects = [];
                break;
            case "ignored-root":
                var ignored = Path.Combine(tree.Repository("b", ignore: "Target/"), "Target");
                roots = [ignored];
                projects = [Path.Combine(ignored, "Target.csproj")];
                break;
            case "existing-scratch":
                Directory.CreateDirectory(scratch);
                break;
            default:
                scratch = Path.Combine(repository, "scratch");
                break;
        }

        var workspaces = new ReferenceWorkspaces();
        var prepared = workspaces.Prepare(
            roots,
            scratch,
            projects,
            IgnoredOmissions.None,
            tree.Output
        );

        var refused = prepared.IsFailed(out var failed, out var layout)
            ? failed.Failure.Stage
            : "prepared";
        if (layout is not null)
        {
            workspaces.Remove(layout);
        }

        await Assert.That(refused).IsEqualTo(stage);
    }

    /// <summary>渡した root と作業 directory をそのまま使い無視対象と道具の出力しか無く写す file が無くても作業 directory を作って所有すること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_explicit_root_and_scratch_are_used_even_without_files_to_copy()
    {
        using var tree = new Tree();
        var repository = tree.Repository("a", ignore: "*.csproj");
        var root = Path.Combine(repository, "Target");
        var output = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
        await File.WriteAllTextAsync(Path.Combine(output, "report.json"), "{}");
        var scratch = Path.Combine(tree.Parent, "scratch");
        var workspaces = new ReferenceWorkspaces();

        var prepared = workspaces.Prepare(
            [root],
            scratch,
            [Path.Combine(root, "Target.csproj")],
            IgnoredOmissions.None,
            output
        );

        if (prepared.IsFailed(out var failed, out var layout))
        {
            Assert.Fail(failed.Failure.Detail);
        }

        var owned = Directory.Exists(scratch);
        workspaces.Remove(layout!);
        await Assert.That(layout!.Roots).IsEquivalentTo([root]);
        await Assert.That(layout.Scratch).IsEqualTo(scratch);
        await Assert.That(layout.Files).IsEmpty();
        await Assert.That(owned).IsTrue();
    }

    /// <summary>
    /// 並んだ root は共通の親を基点に写し root の名前が作業領域の directory の名前と同じでも写し直せること
    /// project を含む出力先は入力と区別しないこと
    /// </summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Sibling_roots_are_copied_from_their_common_parent()
    {
        using var tree = new Tree();
        string[] roots = [tree.Repository("a"), tree.Repository("workspace")];
        string[] projects =
        [
            .. roots.Select(root => Path.Combine(root, "Target", "Target.csproj")),
        ];
        var workspaces = new ReferenceWorkspaces();

        var prepared = workspaces.Prepare(
            roots,
            null,
            projects,
            IgnoredOmissions.None,
            Path.Combine(roots[1], "Target")
        );

        if (prepared.IsFailed(out var failed, out var layout))
        {
            Assert.Fail(failed.Failure.Detail);
        }

        var materialized = workspaces.Materialize(layout!);
        var written = File.Exists(
            Path.Combine(layout!.Workspace, "workspace", "Target", "Target.csproj")
        );
        workspaces.Remove(layout);
        await Assert.That(layout.Base).IsEqualTo(tree.Parent);
        await Assert.That(layout.Files).Contains(Path.Combine("a", "Target", "Target.csproj"));
        await Assert.That(layout.OutputRoot).IsNull();
        await Assert
            .That(
                materialized.IsFailed(out var unmaterialized, out _)
                    ? unmaterialized.Failure.Detail
                    : ""
            )
            .IsEmpty();
        await Assert.That(written).IsTrue();
    }

    /// <summary>Git の作業木を並べる親(一時 directory の中に配置)</summary>
    private sealed class Tree : IDisposable
    {
        /// <summary>link を解いた親の path</summary>
        public string Parent { get; } =
            WorkspacePaths.Real(Directory.CreateTempSubdirectory("reference-roots").FullName)!;

        /// <summary>root の外の道具の出力先</summary>
        public string Output => Path.Combine(Parent, "output");

        /// <summary>`Target/Target.csproj` を置いて無視しなければ追跡する作業木の作成</summary>
        /// <param name="name">親の下の作業木の名前</param>
        /// <param name="ignore">作業木の .gitignore(不在なら無視対象なし)</param>
        /// <returns>作業木の root</returns>
        public string Repository(string name, string? ignore = null)
        {
            var root = Path.Combine(Parent, name);
            Directory.CreateDirectory(Path.Combine(root, "Target"));
            FixtureGit.Run(root, "init", "-q");
            File.WriteAllText(Path.Combine(root, "Target", "Target.csproj"), "<Project />");
            if (ignore is not null)
            {
                File.WriteAllText(Path.Combine(root, ".gitignore"), ignore);
            }

            FixtureGit.Run(root, "add", "-A");
            return root;
        }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(Parent, recursive: true);
    }
}
