using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class IgnoredInputsFacts
{
    /// <summary>build の生成先と道具の出力先にある無視対象を宣言なしで省き、それ以外の無視対象を全て診断に挙げること</summary>
    /// <param name="added">生成物だけの作業木に足す無視対象。空なら足さない</param>
    /// <param name="refused">診断が挙げる path。空なら省く</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("", "")]
    [Arguments("Target/data/input.txt", "Target/data")]
    [Arguments("data/input.txt,Target/data/input.txt", "data,Target/data")]
    [Arguments("tools/bin/Tool.dll", "tools")]
    [Arguments("out/notes/data/input.txt", "")]
    public async Task Ignored_outputs_need_no_declaration(string added, string refused)
    {
        string[] outputs =
        [
            "Target/bin/Debug/net10.0/Target.dll",
            "Target/bin/Release/net8.0/Stale.txt",
            "Target/obj/project.assets.json",
            "Target/TestResults/run.trx",
            "Unbuilt/Unbuilt.csproj",
            "Unbuilt/bin/Debug/Unbuilt.dll",
            "Removed/bin/Debug/Removed.dll",
            "Removed/obj/project.assets.json",
            "custom/net10.0/Target.dll",
            ".mutation-output/reports/mutation-report.json",
            "out/reports/bin/report.json",
        ];
        using var tree = new IgnoredTree();
        await tree.CreateAsync(
            "bin/\nobj/\nTestResults/\ndata/\ncustom/\n.mutation-output/\n",
            [.. outputs, .. added.Split(',', StringSplitOptions.RemoveEmptyEntries)]
        );
        var layout = tree.Prepare("out");

        var evaluated = Evaluated(
            1,
            Path.Combine(layout.Workspace, "Target", "Target.csproj"),
            ("OutputPath", "../custom/net10.0/")
        );
        var failure = Read(evaluated, binlog => IgnoredInputs.Check(layout, binlog));

        if (refused.Length == 0)
        {
            await Assert.That(failure).IsNull();
            return;
        }

        foreach (var path in refused.Split(','))
        {
            await Assert
                .That(failure!.Detail)
                .Contains($"'{path.Replace('/', Path.DirectorySeparatorChar)}'");
        }
    }

    /// <summary>道具の出力先の追跡していない file を写さず、追跡している file は写すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Untracked_files_of_the_tool_output_are_not_copied()
    {
        using var tree = new IgnoredTree();
        await tree.CreateAsync(
            "bin/\n",
            ["out/reports/report.json", "out/baseline.json", "outer/input.txt"]
        );
        FixtureGit.Run(tree.Root, "add", "out/baseline.json");

        var layout = tree.Prepare("out");

        await Assert
            .That(File.Exists(Path.Combine(layout.Source, "out", "baseline.json")))
            .IsTrue();
        await Assert.That(File.Exists(Path.Combine(layout.Source, "outer", "input.txt"))).IsTrue();
        await Assert
            .That(File.Exists(Path.Combine(layout.Source, "out", "reports", "report.json")))
            .IsFalse();
    }

    /// <summary>project を含む directory を出力先にしても、その中の入力を写し、無視対象を拒むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_output_directory_that_holds_a_project_keeps_its_inputs()
    {
        using var tree = new IgnoredTree();
        await tree.CreateAsync("data/\n", ["Target/Untracked.cs", "Target/data/input.txt"]);

        var layout = tree.Prepare(".");
        var evaluated = Evaluated(
            1,
            Path.Combine(layout.Workspace, "Target", "Target.csproj"),
            ("OutputPath", "../Target/")
        );
        var failure = Read(evaluated, binlog => IgnoredInputs.Check(layout, binlog));

        await Assert
            .That(File.Exists(Path.Combine(layout.Source, "Target", "Untracked.cs")))
            .IsTrue();
        await Assert.That(failure!.Detail).Contains($"'{Path.Combine("Target", "data")}'");
    }

    /// <summary>Target/Target.csproj を持つ Git の作業木とその写し</summary>
    private sealed class IgnoredTree : IDisposable
    {
        /// <summary>写しを作って消す検査対象</summary>
        private readonly ReferenceWorkspaces workspaces = new();

        /// <summary>最後に作った写し</summary>
        private ReferenceLayout? layout;

        /// <summary>作業木の root</summary>
        public string Root { get; } =
            Directory.CreateTempSubdirectory("ignored-outputs-facts").FullName;

        /// <summary>無視する規則と file の作成</summary>
        /// <param name="rules">.gitignore の内容</param>
        /// <param name="files">root 相対の file</param>
        /// <returns>作成の完了</returns>
        public async Task CreateAsync(string rules, IEnumerable<string> files)
        {
            FixtureGit.Run(Root, "init", "-q");
            await File.WriteAllTextAsync(Path.Combine(Root, ".gitignore"), rules);
            foreach (
                var file in files
                    .Append("Target/Target.csproj")
                    .Select(relative => Path.Combine(Root, relative))
            )
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, "x");
            }
        }

        /// <summary>道具の出力先を除いた写しの作成</summary>
        /// <param name="output">root 相対の道具の出力先</param>
        /// <returns>写しの配置</returns>
        public ReferenceLayout Prepare(string output)
        {
            var project = Path.Combine(Root, "Target", "Target.csproj");
            var prepared = workspaces.Prepare(
                [Root],
                null,
                [project],
                IgnoredOmissions.From([], Root),
                Path.Combine(Root, output)
            );
            return layout = prepared.IsFailed(out var failed, out var created)
                ? throw new InvalidOperationException(failed.Failure.Detail)
                : created;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (layout is { } created)
            {
                workspaces.Remove(created);
            }

            Directory.Delete(Root, recursive: true);
        }
    }
}
