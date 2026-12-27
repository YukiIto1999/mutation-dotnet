using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>配備済みのテスト出力の写しが、実行のたびに元の内容へ戻ることの検査</summary>
public sealed class SwapLaneFacts : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("swap-lane-facts-").FullName;

    /// <summary>写しへの変更が何であっても、復元で写しが配備と同じ木に戻り、写しの外は変わらないこと</summary>
    /// <param name="change">一件の実行が写しに残した変更</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(Change.FileRewritten)]
    [Arguments(Change.FileRewrittenKeepingTime)]
    [Arguments(Change.FileBecameDirectory)]
    [Arguments(Change.DirectoryBecameFile)]
    [Arguments(Change.DirectoryBecameLinkOutside)]
    [Arguments(Change.LinkToOutsideAdded)]
    [Arguments(Change.FileBecameLinkOutside)]
    [Arguments(Change.OutputRemoved)]
    public async Task Every_change_is_undone_without_touching_anything_outside(Change change)
    {
        var deployed = Deploy();
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "input.txt"), "kept");
        var lane = new SwapLane(
            deployed,
            Path.Combine(root, "lane"),
            Path.Combine(root, "results")
        );
        Leave(lane.Output, outside, change);

        lane.Restore();

        await Assert.That(Tree(lane.Output)).IsEqualTo(Tree(deployed));
        await Assert.That(Tree(outside)).IsEqualTo("input.txt=kept");
    }

    /// <summary>テストが内容を変えずに更新時刻か権限だけを変えた file も、配備と同じ状態に戻ること</summary>
    [Test]
    public async Task The_time_and_the_mode_of_an_unchanged_file_are_restored()
    {
        var deployed = Deploy();
        var lane = new SwapLane(
            deployed,
            Path.Combine(root, "lane"),
            Path.Combine(root, "results")
        );
        var touched = Path.Combine(lane.Output, "Target.dll");
        var opened = Path.Combine(lane.Output, "data", "input.txt");
        File.SetLastWriteTimeUtc(touched, DateTime.UnixEpoch);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(opened, File.GetUnixFileMode(opened) | UnixFileMode.OtherExecute);
        }

        lane.Restore();

        await Assert
            .That(File.GetLastWriteTimeUtc(touched))
            .IsEqualTo(File.GetLastWriteTimeUtc(Path.Combine(deployed, "Target.dll")));
        await Assert
            .That(new FileInfo(opened).UnixFileMode)
            .IsEqualTo(new FileInfo(Path.Combine(deployed, "data", "input.txt")).UnixFileMode);
    }

    /// <summary>テストが書き込みの権限を外した file と directory も戻せること</summary>
    [Test]
    public async Task Entries_whose_permissions_a_test_removed_are_restored()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var deployed = Deploy();
        var lane = new SwapLane(
            deployed,
            Path.Combine(root, "lane"),
            Path.Combine(root, "results")
        );
        var data = Path.Combine(lane.Output, "data");
        var added = Directory.CreateDirectory(Path.Combine(lane.Output, "locked")).FullName;
        await File.WriteAllTextAsync(Path.Combine(added, "entry.bin"), "cached");
        File.SetUnixFileMode(Path.Combine(data, "input.txt"), UnixFileMode.None);
        File.SetUnixFileMode(data, UnixFileMode.UserRead);
        File.SetUnixFileMode(added, UnixFileMode.None);

        lane.Restore();

        await Assert.That(Tree(lane.Output)).IsEqualTo(Tree(deployed));
        await Assert
            .That(File.GetUnixFileMode(data))
            .IsEqualTo(File.GetUnixFileMode(Path.Combine(deployed, "data")));
    }

    /// <summary>テストが実行の結果の directory をどう変えても、復元で消え、link の先は残ること</summary>
    /// <param name="left">実行が結果の directory の場所に残したもの</param>
    [Test]
    [Arguments("directory")]
    [Arguments("file")]
    [Arguments("link")]
    [Arguments("dangling")]
    [Arguments("locked")]
    public async Task Results_of_a_run_are_removed_whatever_they_became(string left)
    {
        var results = Path.Combine(root, "results");
        var lane = new SwapLane(Deploy(), Path.Combine(root, "lane"), results);
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "input.txt"), "kept");
        switch (left)
        {
            case "file":
                await File.WriteAllTextAsync(results, "file");
                break;
            case "link":
                Directory.CreateSymbolicLink(results, outside);
                break;
            case "dangling":
                File.CreateSymbolicLink(results, Path.Combine(root, "missing"));
                break;
            default:
                var inner = Directory.CreateDirectory(Path.Combine(results, "inner")).FullName;
                await File.WriteAllTextAsync(Path.Combine(inner, "run.log"), "ran");
                if (left == "locked" && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(inner, UnixFileMode.None);
                }

                break;
        }

        lane.Restore();

        await Assert
            .That(new DirectoryInfo(root).EnumerateFileSystemInfos().Select(entry => entry.Name))
            .DoesNotContain("results");
        await Assert.That(Tree(outside)).IsEqualTo("input.txt=kept");
    }

    /// <summary>pdb は build が assembly の隣に配備した場所でだけ置き換わり、復元で両方が元に戻ること</summary>
    [Test]
    public async Task Symbols_replace_only_those_the_build_deployed()
    {
        var deployed = Deploy();
        var lane = new SwapLane(
            deployed,
            Path.Combine(root, "lane"),
            Path.Combine(root, "results")
        );
        var assembly = Path.Combine(root, "mutant.dll");
        var symbols = Path.Combine(root, "mutant.pdb");
        await File.WriteAllTextAsync(assembly, "mutant");
        await File.WriteAllTextAsync(symbols, "mutant-pdb");

        lane.Put([
            new CompiledAssembly(
                assembly,
                symbols,
                [Path.Combine(deployed, "Target.dll"), Path.Combine(deployed, "data", "Target.dll")]
            ),
        ]);

        await Assert
            .That(Tree(lane.Output))
            .IsEqualTo(
                "Target.dll=mutant\nTarget.pdb=mutant-pdb\ndata/\ndata/Target.dll=mutant\ndata/input.txt=input"
            );
        lane.Restore();
        await Assert.That(Tree(lane.Output)).IsEqualTo(Tree(deployed));
    }

    /// <summary>一件の実行が写しに残す変更</summary>
    public enum Change
    {
        /// <summary>同じ長さの別の内容で file を書き換えた</summary>
        FileRewritten,

        /// <summary>同じ長さの別の内容で file を書き換え、更新時刻を元に戻した</summary>
        FileRewrittenKeepingTime,

        /// <summary>file を消し、同じ名前の directory を作った</summary>
        FileBecameDirectory,

        /// <summary>directory を消し、同じ名前の file を作った</summary>
        DirectoryBecameFile,

        /// <summary>directory を消し、写しの外の directory への link を同じ名前で作った</summary>
        DirectoryBecameLinkOutside,

        /// <summary>写しの外の directory への link を足した</summary>
        LinkToOutsideAdded,

        /// <summary>file を消し、写しの外の file への link を同じ名前で作った</summary>
        FileBecameLinkOutside,

        /// <summary>出力 directory を丸ごと消した</summary>
        OutputRemoved,
    }

    /// <summary>一時 directory の除去</summary>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>対象の assembly を二か所に、pdb を一か所に置いた配備</summary>
    private string Deploy()
    {
        var deployed = Path.Combine(root, "deployed");
        Directory.CreateDirectory(Path.Combine(deployed, "data"));
        File.WriteAllText(Path.Combine(deployed, "Target.dll"), "target");
        File.WriteAllText(Path.Combine(deployed, "Target.pdb"), "target-pdb");
        File.WriteAllText(Path.Combine(deployed, "data", "Target.dll"), "target");
        File.WriteAllText(Path.Combine(deployed, "data", "input.txt"), "input");
        foreach (var file in Directory.EnumerateFiles(deployed, "*", SearchOption.AllDirectories))
        {
            // 配備は走行より前の build が書いた。写しの直後の書き換えと、時計の刻みより近い時刻にしない
            File.SetLastWriteTimeUtc(file, DateTime.UnixEpoch.AddYears(50));
        }

        return deployed;
    }

    /// <summary>写しへの変更一件</summary>
    private static void Leave(string output, string outside, Change change)
    {
        var data = Path.Combine(output, "data");
        var file = Path.Combine(output, "Target.dll");
        switch (change)
        {
            case Change.FileRewritten:
                File.WriteAllText(file, "TARGET");
                break;
            case Change.FileRewrittenKeepingTime:
                var written = File.GetLastWriteTimeUtc(file);
                File.WriteAllText(file, "TARGET");
                File.SetLastWriteTimeUtc(file, written);
                break;
            case Change.FileBecameDirectory:
                File.Delete(file);
                Directory.CreateDirectory(Path.Combine(file, "deep"));
                break;
            case Change.DirectoryBecameFile:
                Directory.Delete(data, recursive: true);
                File.WriteAllText(data, "file");
                break;
            case Change.DirectoryBecameLinkOutside:
                Directory.Delete(data, recursive: true);
                Directory.CreateSymbolicLink(data, outside);
                break;
            case Change.LinkToOutsideAdded:
                Directory.CreateSymbolicLink(Path.Combine(output, "outside"), outside);
                break;
            case Change.FileBecameLinkOutside:
                File.Delete(file);
                File.CreateSymbolicLink(file, Path.Combine(outside, "input.txt"));
                break;
            case Change.OutputRemoved:
                Directory.Delete(output, recursive: true);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }
    }

    /// <summary>directory の中の全 directory と file の中身を、相対 path の順に並べた記述。link は link と記す</summary>
    private static string Tree(string directory) =>
        string.Join(
            '\n',
            new DirectoryInfo(directory)
                .EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
                .Select(entry =>
                    Path.GetRelativePath(directory, entry.FullName).Replace('\\', '/')
                    + entry switch
                    {
                        { LinkTarget: { } target } => "->" + target,
                        FileInfo file => "=" + File.ReadAllText(file.FullName),
                        _ => "/",
                    }
                )
                .Order(StringComparer.Ordinal)
        );
}
