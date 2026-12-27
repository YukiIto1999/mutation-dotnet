using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>Git の作業木から原本を写すときの root と symbolic link と、root の中の別の作業木の規則の検査</summary>
public sealed class ReferenceWorkspacesCopyFacts
{
    /// <summary>同じ root の中を相対で指す link だけを link として写し、root の外か絶対 path を指す link、link の directory を通る file、列挙できない submodule を拒むこと</summary>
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

    /// <summary>root の中の追跡していない作業木と submodule は、それぞれの Git が示す file を写し、その無視対象も照合に残すこと。取得していない submodule は何も写さないこと</summary>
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

    /// <summary>利用者が省略を宣言した無視対象だけを、照合に残さないこと</summary>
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

    /// <summary>root を渡さなければ project を含む作業木の root を使い、作業木で消した追跡中の file は写さないこと</summary>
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

    /// <summary>root を渡さず project が Git の作業木の外にあれば、Git が示した理由を添えて root を決められないと失敗すること</summary>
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

    /// <summary>`src/Real.cs` と `Target/Target.csproj` を追跡する Git の作業木</summary>
    private sealed class Repository : IDisposable
    {
        /// <summary>空の作業木の root の割り当て</summary>
        private Repository() => Root = Directory.CreateTempSubdirectory("reference-copy").FullName;

        /// <summary>作業木の root</summary>
        public string Root { get; }

        /// <summary>作業木の中の project</summary>
        public string Project => Path.Combine(Root, "Target", "Target.csproj");

        /// <summary>道具の出力先</summary>
        public string Output => $"{Root}-output";

        /// <summary>作業木の作成と追跡</summary>
        /// <returns>作業木</returns>
        public static async Task<Repository> CreateAsync()
        {
            var repository = new Repository();
            FixtureGit.Run(repository.Root, "init", "-q");
            Directory.CreateDirectory(Path.Combine(repository.Root, "src"));
            Directory.CreateDirectory(Path.Combine(repository.Root, "Target"));
            await File.WriteAllTextAsync(
                Path.Combine(repository.Root, "src", "Real.cs"),
                "class Real { }"
            );
            await File.WriteAllTextAsync(repository.Project, "<Project />");
            FixtureGit.Run(repository.Root, "add", "-A");
            return repository;
        }

        /// <summary>形ごとの entry の追加</summary>
        /// <param name="shape">entry の形</param>
        /// <returns>追加の完了</returns>
        public async Task AddAsync(string shape)
        {
            var source = Path.Combine(Root, "src");
            switch (shape)
            {
                case "relative-link":
                    File.CreateSymbolicLink(Path.Combine(source, "Alias.cs"), "Real.cs");
                    break;
                case "absolute-link":
                    File.CreateSymbolicLink(
                        Path.Combine(source, "Alias.cs"),
                        Path.Combine(source, "Real.cs")
                    );
                    break;
                case "outside-link":
                    File.CreateSymbolicLink(
                        Path.Combine(source, "Alias.cs"),
                        Path.Combine("..", "..", "Outside.cs")
                    );
                    break;
                case "linked-directory":
                    Directory.CreateDirectory(Path.Combine(Root, "linked", "deep"));
                    await File.WriteAllTextAsync(
                        Path.Combine(Root, "linked", "deep", "Shared.cs"),
                        "class Shared { }"
                    );
                    FixtureGit.Run(Root, "add", "-A");
                    // 置き換えた link 自身を写す対象に含めず、link を通る追跡中の file だけで拒ませる
                    await File.WriteAllTextAsync(
                        Path.Combine(Root, ".git", "info", "exclude"),
                        "linked"
                    );
                    Directory.Move(Path.Combine(Root, "linked"), Path.Combine(Root, "shared"));
                    Directory.CreateSymbolicLink(Path.Combine(Root, "linked"), "shared");
                    break;
                case "nested-repository":
                    await NestAsync();
                    break;
                case "module":
                    await NestAsync();
                    TrackModule();
                    break;
                case "absent-module":
                    Directory.CreateDirectory(Path.Combine(Root, "module"));
                    TrackModule();
                    break;
                case "module-without-repository":
                    Directory.CreateDirectory(Path.Combine(Root, "module"));
                    await File.WriteAllTextAsync(
                        Path.Combine(Root, "module", "Library.cs"),
                        "class Library { }"
                    );
                    TrackModule();
                    break;
                default:
                    await File.WriteAllTextAsync(
                        Path.Combine(Root, "Target", "Stale.cs"),
                        "class Stale { }"
                    );
                    FixtureGit.Run(Root, "add", "-A");
                    File.Delete(Path.Combine(Root, "Target", "Stale.cs"));
                    break;
            }
        }

        /// <summary>`module` を submodule として追跡する index の entry の追加</summary>
        private void TrackModule() =>
            FixtureGit.Run(
                Root,
                "update-index",
                "--add",
                "--cacheinfo",
                $"160000,{new string('b', 40)},module"
            );

        /// <summary>`Library.cs` を追跡し `Secret.cs` を無視する作業木の、`module` への作成</summary>
        private async Task NestAsync()
        {
            var module = Path.Combine(Root, "module");
            Directory.CreateDirectory(module);
            FixtureGit.Run(module, "init", "-q");
            await File.WriteAllTextAsync(Path.Combine(module, ".gitignore"), "Secret.cs");
            await File.WriteAllTextAsync(Path.Combine(module, "Library.cs"), "class Library { }");
            await File.WriteAllTextAsync(Path.Combine(module, "Secret.cs"), "class Secret { }");
            FixtureGit.Run(module, "add", "-A");
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Directory.Delete(Root, recursive: true);
            if (Directory.Exists(Output))
            {
                Directory.Delete(Output, recursive: true);
            }
        }
    }
}
