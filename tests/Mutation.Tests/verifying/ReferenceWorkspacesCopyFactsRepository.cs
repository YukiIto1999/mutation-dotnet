namespace Mutation.Tests;

public sealed partial class ReferenceWorkspacesCopyFacts
{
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
                    await LinkDirectoryAsync();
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

        /// <summary>追跡中の file を持つ `linked/deep` を `shared` を指す directory の link へ置き換えた作業木</summary>
        private async Task LinkDirectoryAsync()
        {
            Directory.CreateDirectory(Path.Combine(Root, "linked", "deep"));
            await File.WriteAllTextAsync(
                Path.Combine(Root, "linked", "deep", "Shared.cs"),
                "class Shared { }"
            );
            FixtureGit.Run(Root, "add", "-A");
            // 置き換えた link 自身を写す対象に含めず link を通る追跡中の file だけで拒ませるための設定
            await File.WriteAllTextAsync(Path.Combine(Root, ".git", "info", "exclude"), "linked");
            Directory.Move(Path.Combine(Root, "linked"), Path.Combine(Root, "shared"));
            Directory.CreateSymbolicLink(Path.Combine(Root, "linked"), "shared");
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

        /// <summary>`Library.cs` を追跡し `Secret.cs` を無視する作業木の作成(作成先は `module`)</summary>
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
