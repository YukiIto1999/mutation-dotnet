using Mutation.Application;

namespace Mutation.Tests;

public sealed partial class SwapLaneFacts
{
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
}
