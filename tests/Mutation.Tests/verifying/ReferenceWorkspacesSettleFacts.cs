using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>候補群が共有する作業領域でテストの実行が残した状態を次の変異へ渡さない片付けの検査</summary>
public sealed class ReferenceWorkspacesSettleFacts
{
    /// <summary>実行が足した file と directory は消えて元からあった file はそのまま残ること</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task Files_and_directories_added_by_a_test_run_are_removed()
    {
        using var scratch = new Scratch();
        var layout = scratch.Layout;
        await File.WriteAllTextAsync(Path.Combine(layout.Workspace, "bin", "Target.dll"), "built");
        var workspaces = new ReferenceWorkspaces();
        var mark = workspaces.Mark(layout);

        await File.WriteAllTextAsync(Path.Combine(layout.Workspace, "bin", "state.marker"), "used");
        await File.WriteAllTextAsync(Path.Combine(layout.Workspace, ".cache"), "used");
        Directory.CreateDirectory(Path.Combine(layout.Workspace, "bin", "TestResults", "logs"));
        await File.WriteAllTextAsync(
            Path.Combine(layout.Workspace, "bin", "TestResults", "logs", "run.log"),
            "log"
        );

        await Assert.That(workspaces.Settle(layout, mark)).IsNull();
        await Assert
            .That(
                Directory
                    .EnumerateFileSystemEntries(layout.Workspace, "*", SearchOption.AllDirectories)
                    .Order(StringComparer.Ordinal)
            )
            .IsEquivalentTo([
                Path.Combine(layout.Workspace, "bin"),
                Path.Combine(layout.Workspace, "bin", "Target.dll"),
            ]);
    }

    /// <summary>
    /// 実行が足した directory は権限を外したままでも消えること
    /// 足した link は指す先を残して消えること
    /// 中身の無い directory を消していれば戻ること
    /// </summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task Locked_and_linked_leftovers_and_removed_empty_directories_are_settled()
    {
        using var scratch = new Scratch();
        var layout = scratch.Layout;
        var empty = Directory
            .CreateDirectory(Path.Combine(layout.Workspace, "obj", "empty"))
            .FullName;
        var outside = Directory.CreateDirectory(Path.Combine(layout.Scratch, "outside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "kept.txt"), "kept");
        var workspaces = new ReferenceWorkspaces();
        var mark = workspaces.Mark(layout);

        Lock(layout);
        Directory.CreateSymbolicLink(Path.Combine(layout.Workspace, "bin", "link"), outside);
        Directory.Delete(empty);

        await Assert.That(workspaces.Settle(layout, mark)).IsNull();
        await Assert
            .That(
                Directory.EnumerateFileSystemEntries(
                    layout.Workspace,
                    "*",
                    SearchOption.AllDirectories
                )
            )
            .IsEquivalentTo([
                Path.Combine(layout.Workspace, "bin"),
                Path.Combine(layout.Workspace, "obj"),
                empty,
            ]);
        await Assert.That(File.Exists(Path.Combine(outside, "kept.txt"))).IsTrue();
    }

    /// <summary>元からある link の中へは入らず link の先の中身が増えても link を残すこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task A_directory_behind_an_existing_link_is_left_alone()
    {
        using var scratch = new Scratch();
        var layout = scratch.Layout;
        var outside = Directory.CreateDirectory(Path.Combine(layout.Scratch, "outside")).FullName;
        var link = Directory.CreateSymbolicLink(
            Path.Combine(layout.Workspace, "bin", "link"),
            outside
        );
        var workspaces = new ReferenceWorkspaces();
        var mark = workspaces.Mark(layout);

        await File.WriteAllTextAsync(Path.Combine(outside, "added.txt"), "added");

        await Assert.That(workspaces.Settle(layout, mark)).IsNull();
        await Assert.That(File.Exists(Path.Combine(link.FullName, "added.txt"))).IsTrue();
    }

    /// <summary>実行が元からあった file か link を書き換えるか消すか元からあった directory を読めなくした場合に足した分を消すだけでは戻らないと報告すること</summary>
    /// <param name="change">実行による元の file か link か directory の変更</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments("rewrite")]
    [Arguments("rewrite and restore the time")]
    [Arguments("delete")]
    [Arguments("unlink")]
    [Arguments("replace the link by a directory")]
    [Arguments("lock an existing directory")]
    public async Task A_test_run_that_changes_an_existing_file_cannot_be_settled(string change)
    {
        using var scratch = new Scratch();
        var layout = scratch.Layout;
        var cache = Directory
            .CreateDirectory(Path.Combine(layout.Workspace, "bin", "cache"))
            .FullName;
        var data = Path.Combine(layout.Workspace, "bin", "data.db");
        await File.WriteAllTextAsync(data, "seed");
        File.SetLastWriteTimeUtc(data, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var link = Path.Combine(layout.Workspace, "bin", "link");
        Directory.CreateSymbolicLink(link, layout.Scratch);
        var workspaces = new ReferenceWorkspaces();
        var mark = workspaces.Mark(layout);

        switch (change)
        {
            case "rewrite":
                await File.WriteAllTextAsync(data, "rows");
                break;
            case "rewrite and restore the time":
                if (!OperatingSystem.IsLinux())
                {
                    return;
                }

                await File.WriteAllTextAsync(data, "rows");
                File.SetLastWriteTimeUtc(data, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                break;
            case "delete":
                File.Delete(data);
                break;
            case "unlink":
                File.Delete(link);
                break;
            case "lock an existing directory":
                await File.WriteAllTextAsync(Path.Combine(cache, "added.bin"), "added");
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                File.SetUnixFileMode(cache, UnixFileMode.None);
                break;
            default:
                File.Delete(link);
                Directory.CreateDirectory(link);
                break;
        }

        await Assert.That(workspaces.Settle(layout, mark)?.Stage).IsEqualTo("settle");
    }

    /// <summary>テストが権限を外したまま残した directory があっても作業領域を写し直せて最後に作業先ごと消えること</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task A_directory_a_test_locked_does_not_block_a_new_copy_or_the_removal()
    {
        using var scratch = new Scratch();
        var layout = scratch.Layout;
        Lock(layout);
        var workspaces = new ReferenceWorkspaces();

        await Assert.That(workspaces.Materialize(layout).IsFailed(out _, out _)).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(layout.Workspace, "bin"))).IsFalse();

        Lock(layout);
        workspaces.Remove(layout);
        await Assert.That(Directory.Exists(layout.Scratch)).IsFalse();
    }

    /// <summary>file を持ち全ての権限を外した directory を作業領域の中に残す処理</summary>
    private static void Lock(ReferenceLayout layout)
    {
        var locked = Directory
            .CreateDirectory(Path.Combine(layout.Workspace, "bin", "locked"))
            .FullName;
        File.WriteAllText(Path.Combine(locked, "entry.bin"), "used");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(locked, UnixFileMode.None);
        }
    }

    /// <summary>作業領域だけを持つ一時の配置</summary>
    private sealed class Scratch : IDisposable
    {
        private readonly string root = Directory.CreateTempSubdirectory("settle-").FullName;

        public Scratch()
        {
            Directory.CreateDirectory(Path.Combine(root, "workspace", "bin"));
            Layout = new ReferenceLayout(
                root,
                Path.Combine(root, "source"),
                Path.Combine(root, "workspace"),
                root,
                [root],
                [],
                []
            );
        }

        public ReferenceLayout Layout { get; }

        public void Dispose() => TestLeftovers.Discard(root);
    }
}
