using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>Git の作業木から原本を写すときに root と symbolic link と root の中にある別の作業木に適用する規則の検査</summary>
public sealed partial class ReferenceWorkspacesCopyFacts
{
    /// <summary>
    /// 同じ root の中を相対で指す link だけを link として写すこと
    /// root の外か絶対 path を指す link と link の directory を通る file と列挙できない submodule を拒むこと
    /// </summary>
    /// <param name="shape">作業木に足す entry の形</param>
    /// <param name="copied">原本を作れるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("relative-link", true)]
    [Arguments("absolute-link", false)]
    [Arguments("outside-link", false)]
    [Arguments("linked-directory", false)]
    [Arguments("module-without-repository", false)]
    public async Task Only_relative_links_inside_the_root_are_copied(string shape, bool copied)
    {
        using var repository = await Repository.CreateAsync();
        await repository.AddAsync(shape);
        var workspaces = new ReferenceWorkspaces();

        var prepared = workspaces.Prepare(
            [repository.Root],
            null,
            [repository.Project],
            IgnoredOmissions.None,
            repository.Output
        );

        if (prepared.IsFailed(out var failed, out var layout))
        {
            await Assert.That(copied).IsFalse();
            await Assert.That(failed.Failure.Stage).IsEqualTo("copy");
            return;
        }

        var target = new FileInfo(Path.Combine(layout.Source, "src", "Alias.cs")).LinkTarget;
        workspaces.Remove(layout);
        await Assert.That(copied).IsTrue();
        await Assert.That(layout.Links).IsEquivalentTo([Path.Combine("src", "Alias.cs")]);
        await Assert.That(target).IsEqualTo("Real.cs");
    }

    /// <summary>
    /// root の中の追跡していない作業木と submodule はそれぞれの Git が示す file を写してその無視対象も照合に残すこと
    /// 取得していない submodule は何も写さないこと
    /// </summary>
    /// <param name="shape">root の中に置く作業木の形</param>
    /// <param name="copied">その作業木の file を写すか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("nested-repository", true)]
    [Arguments("module", true)]
    [Arguments("absent-module", false)]
    public async Task Worktrees_inside_the_root_are_copied_by_their_own_listing(
        string shape,
        bool copied
    )
    {
        using var repository = await Repository.CreateAsync();
        await repository.AddAsync(shape);
        var workspaces = new ReferenceWorkspaces();

        var prepared = workspaces.Prepare(
            [repository.Root],
            null,
            [repository.Project],
            IgnoredOmissions.None,
            repository.Output
        );

        if (prepared.IsFailed(out var failed, out var layout))
        {
            Assert.Fail(failed.Failure.Detail);
        }

        var written = File.Exists(Path.Combine(layout!.Source, "module", "Library.cs"));
        workspaces.Remove(layout);
        await Assert.That(written).IsEqualTo(copied);
        await Assert
            .That(layout.Files.Contains(Path.Combine("module", "Library.cs")))
            .IsEqualTo(copied);
        await Assert
            .That(
                layout.IgnoredPaths.Contains(Path.Combine(repository.Root, "module", "Secret.cs"))
            )
            .IsEqualTo(copied);
    }

    /// <summary>利用者が省略を宣言した無視対象だけを照合に残さないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Ignored_paths_declared_as_omitted_are_not_kept_for_the_check()
    {
        using var repository = await Repository.CreateAsync();
        await File.WriteAllLinesAsync(
            Path.Combine(repository.Root, ".git", "info", "exclude"),
            ["notes.txt", "secret.txt"]
        );
        await File.WriteAllTextAsync(Path.Combine(repository.Root, "notes.txt"), "x");
        await File.WriteAllTextAsync(Path.Combine(repository.Root, "secret.txt"), "x");
        var workspaces = new ReferenceWorkspaces();

        var prepared = workspaces.Prepare(
            [repository.Root],
            null,
            [repository.Project],
            IgnoredOmissions.From(["notes.txt"], repository.Root),
            repository.Output
        );

        if (prepared.IsFailed(out var failed, out var layout))
        {
            Assert.Fail(failed.Failure.Detail);
        }

        workspaces.Remove(layout!);
        await Assert
            .That(layout!.IgnoredPaths)
            .IsEquivalentTo([Path.Combine(repository.Root, "secret.txt")]);
    }

    /// <summary>root を渡さなければ project を含む作業木の root を使い作業木で消した追跡中の file は写さないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Without_roots_the_worktree_of_the_project_is_copied_as_it_is_now()
    {
        using var repository = await Repository.CreateAsync();
        await repository.AddAsync("deleted");
        var workspaces = new ReferenceWorkspaces();

        var prepared = workspaces.Prepare(
            [],
            null,
            [repository.Project],
            IgnoredOmissions.None,
            repository.Output
        );

        if (prepared.IsFailed(out var failed, out var layout))
        {
            Assert.Fail(failed.Failure.Detail);
        }

        workspaces.Remove(layout!);
        await Assert.That(layout!.Roots).IsEquivalentTo([repository.Root]);
        await Assert
            .That(layout.Files)
            .IsEquivalentTo([
                Path.Combine("Target", "Target.csproj"),
                Path.Combine("src", "Real.cs"),
            ]);
    }

    /// <summary>作業 directory を指定しなければ source の写しを置く directory は一時 directory の中にあり利用者だけが開けること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_default_scratch_directory_opens_only_to_its_owner()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var repository = await Repository.CreateAsync();
        var workspaces = new ReferenceWorkspaces();

        var prepared = workspaces.Prepare(
            [],
            null,
            [repository.Project],
            IgnoredOmissions.None,
            repository.Output
        );

        if (prepared.IsFailed(out var failed, out var layout))
        {
            Assert.Fail(failed.Failure.Detail);
        }

        var mode = File.GetUnixFileMode(layout!.Scratch);
        workspaces.Remove(layout);
        await Assert
            .That(mode)
            .IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>root を渡さず project が Git の作業木の外にあれば Git が示した理由を添えて root を決められないと失敗すること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_project_outside_any_worktree_has_no_default_root()
    {
        var root = Directory.CreateTempSubdirectory("reference-copy-plain").FullName;
        try
        {
            var project = Path.Combine(root, "Target.csproj");
            await File.WriteAllTextAsync(project, "x");

            var prepared = new ReferenceWorkspaces().Prepare(
                [],
                null,
                [project],
                IgnoredOmissions.None,
                Path.Combine(root, "out")
            );

            var refusal = prepared.IsFailed(out var failed, out _)
                ? failed.Failure
                : new ReferenceFailure("prepared", "");
            await Assert.That(refusal.Stage).IsEqualTo("roots");
            await Assert.That(refusal.Detail.TrimEnd()).DoesNotEndWith(":");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
