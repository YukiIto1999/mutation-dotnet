using Mutation.Application;
using Mutation.Infrastructure;

namespace Mutation.Tests;

public sealed partial class SwapLaneFacts
{
    /// <summary>前のテストが配備に残した socket と名前付き pipe は長さ 0 の file として写り、指す先の無い link と循環する link は写らず、写しへの変更も戻ること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Entries_without_content_in_the_deployed_output_do_not_stop_the_copy()
    {
        if (!StatXStamps.Available)
        {
            return;
        }

        var deployed = Deploy();
        var ordinary = Tree(deployed);
        using var socket = SpecialFiles.Create("socket", Path.Combine(deployed, "z-1"));
        using var fifo = SpecialFiles.Create("fifo", Path.Combine(deployed, "z-2"));
        using var dangling = SpecialFiles.Create("absent", Path.Combine(deployed, "z-3"));
        using var cyclic = SpecialFiles.Create("z-4", Path.Combine(deployed, "z-4"));
        var expected = $"{ordinary}\nz-1=\nz-2=";

        var lane = await Bounded(() =>
            new SwapLane(deployed, Path.Combine(root, "lane"), Path.Combine(root, "results"))
        );
        await Assert.That(Tree(lane.Output)).IsEqualTo(expected);

        await File.WriteAllTextAsync(Path.Combine(lane.Output, "z-1"), "written");
        File.Delete(Path.Combine(lane.Output, "z-2"));
        await Bounded(() =>
        {
            lane.Restore();
            return lane;
        });

        await Assert.That(Tree(lane.Output)).IsEqualTo(expected);

        // 写しが配備のままでも、内容の照合のために socket や名前付き pipe を開かない
        await Bounded(() =>
        {
            lane.Restore();
            return lane;
        });
    }

    /// <summary>長さ 0 の通常の file も、配備の更新時刻と権限で写ること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_empty_file_keeps_its_time_and_its_mode()
    {
        var deployed = Deploy();
        var marker = Path.Combine(deployed, "marker");
        await File.WriteAllTextAsync(marker, "");
        File.SetLastWriteTimeUtc(marker, DateTime.UnixEpoch);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(marker, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        var lane = new SwapLane(
            deployed,
            Path.Combine(root, "lane"),
            Path.Combine(root, "results")
        );

        var copied = new FileInfo(Path.Combine(lane.Output, "marker"));
        await Assert.That(copied.LastWriteTimeUtc).IsEqualTo(DateTime.UnixEpoch);
        await Assert.That(copied.UnixFileMode).IsEqualTo(new FileInfo(marker).UnixFileMode);
    }

    /// <summary>配備の link は、指す先の内容を持つ file として写り、写しの書き換えが指す先に届かないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_link_in_the_deployed_output_is_copied_as_the_file_it_points_to()
    {
        var deployed = Deploy();
        var outside = Path.Combine(root, "shared.txt");
        await File.WriteAllTextAsync(outside, "shared");
        File.CreateSymbolicLink(Path.Combine(deployed, "z-link"), outside);
        var lane = new SwapLane(
            deployed,
            Path.Combine(root, "lane"),
            Path.Combine(root, "results")
        );
        var copied = Path.Combine(lane.Output, "z-link");

        await File.WriteAllTextAsync(copied, "written");
        await Assert.That(await File.ReadAllTextAsync(outside)).IsEqualTo("shared");
        lane.Restore();

        await Assert.That(new FileInfo(copied).LinkTarget).IsNull();
        await Assert.That(await File.ReadAllTextAsync(copied)).IsEqualTo("shared");
    }

    /// <summary>名前付き pipe の書き手を待って止まる誤りを、検査の停止でなく失敗にする実行</summary>
    /// <param name="work">写しの作成か復元</param>
    /// <returns>写し</returns>
    private static Task<SwapLane> Bounded(Func<SwapLane> work) =>
        Task.Run(work).WaitAsync(TimeSpan.FromSeconds(30));
}
