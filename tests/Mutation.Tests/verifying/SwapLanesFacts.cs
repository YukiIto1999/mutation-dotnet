using Mutation.Application;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>配備済みのテスト出力の隣に並べる写しの置き場と、使い終わった写しの除去の検査</summary>
public sealed class SwapLanesFacts : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("swap-lanes-facts-").FullName;

    /// <summary>写しは配備と同じ親に並び、閉じると配備だけが残ること</summary>
    [Test]
    public async Task Lanes_stand_beside_the_deployed_output_and_leave_nothing()
    {
        var deployed = Deploy();
        var results = Path.Combine(root, "results");
        using (var lanes = new SwapLanes(deployed, results, 2))
        {
            var parents = await Task.WhenAll(
                Enumerable
                    .Range(0, lanes.Count)
                    .Select(_ =>
                        lanes.UseAsync(async lane =>
                        {
                            Directory.CreateDirectory(lane.Results);
                            await Task.Yield();
                            return Path.GetDirectoryName(lane.Output);
                        })
                    )
            );

            await Assert
                .That(parents)
                .IsEquivalentTo([Path.GetDirectoryName(deployed), Path.GetDirectoryName(deployed)]);
            await Assert.That(Beside(deployed)).Count().IsEqualTo(3);
        }

        await Assert.That(Beside(deployed)).IsEmpty();
        await Assert.That(Directory.Exists(results)).IsFalse();
    }

    /// <summary>次の走行が、強制終了した走行の占有の file に書かれた写しだけを消し、使用中の写し、名前の似た別のもの、配備は残すこと</summary>
    [Test]
    public async Task Only_lanes_of_a_run_that_died_are_swept()
    {
        var deployed = Deploy();
        using var used = new SwapLanes(deployed, Path.Combine(root, "used"), 1);
        var output = await used.UseAsync(lane => Task.FromResult(lane.Output));
        var abandoned = deployed + ".mutation-0badc0de";
        Directory.CreateDirectory(Path.Combine(abandoned + "-0", "data"));
        Directory.CreateDirectory(abandoned + "-10");
        var name = Path.GetFileName(abandoned);
        await File.WriteAllTextAsync(abandoned + ".lock", $"{name}-0\n{name}-1\n{name}-10\n");
        string[] kept =
        [
            Directory.CreateDirectory(deployed + ".other").FullName,
            Directory.CreateDirectory(abandoned + "-backup").FullName,
        ];

        using var next = new SwapLanes(deployed, Path.Combine(root, "next"), 1);

        await Assert
            .That(
                Beside(deployed)
                    .Where(entry => entry.StartsWith(abandoned, StringComparison.Ordinal))
            )
            .IsEquivalentTo([kept[1]]);
        await Assert.That(File.Exists(Path.Combine(output, "Tests.dll"))).IsTrue();
        await Assert.That(Directory.Exists(kept[0])).IsTrue();
        await Assert.That(File.Exists(Path.Combine(deployed, "Tests.dll"))).IsTrue();
    }

    /// <summary>この道具の記録でない file と、記録の名前でも写しでないものを挙げる file は、挙げられたものごと残ること</summary>
    /// <param name="record">配備の名前に続く、隣にある file の名前</param>
    /// <param name="named">その file が挙げる、配備の名前に続く directory の名前</param>
    [Test]
    [Arguments(".mutation-notes.lock", ".mutation-notes-0")]
    [Arguments(".mutation-0BADC0DE.lock", ".mutation-0BADC0DE-0")]
    [Arguments(".mutation-0badc0de.lock.bak", ".mutation-0badc0de-0")]
    [Arguments(".mutation-0badc0de.lock", ".mutation-0badc0de-backup")]
    [Arguments(".mutation-0badc0de.lock", ".mutation-0badc0de-")]
    [Arguments(".mutation-0badc0de.lock", ".mutation-0badc0de-0x")]
    [Arguments(".mutation-0badc0de.lock", ".mutation-0badc0df-0")]
    [Arguments(".mutation-0badc0de.lock", ".other")]
    public async Task Files_written_by_others_are_kept(string record, string named)
    {
        var deployed = Deploy();
        var directory = Directory.CreateDirectory(deployed + named).FullName;
        await File.WriteAllTextAsync(deployed + record, Path.GetFileName(directory));

        new SwapLanes(deployed, Path.Combine(root, "results"), 1).Dispose();

        await Assert.That(Beside(deployed)).IsEquivalentTo([directory, deployed + record]);
    }

    /// <summary>写しの名前と一緒に別のものも挙げる記録は、この道具の記録と言えないので、挙げられたものを一つも消さないこと</summary>
    [Test]
    public async Task A_record_that_also_names_something_else_deletes_nothing()
    {
        var deployed = Deploy();
        var record = deployed + ".mutation-0badc0de.lock";
        string[] named =
        [
            Directory.CreateDirectory(deployed + ".mutation-0badc0de-0").FullName,
            Directory.CreateDirectory(deployed + ".other").FullName,
        ];
        await File.WriteAllLinesAsync(
            record,
            named.Select(directory => Path.GetFileName(directory))
        );

        new SwapLanes(deployed, Path.Combine(root, "results"), 1).Dispose();

        await Assert.That(Beside(deployed)).IsEquivalentTo([.. named, record]);
    }

    /// <summary>消せない写しは占有の file とともに残り、消せるようになった後の走行が消すこと</summary>
    [Test]
    public async Task Lanes_that_cannot_be_removed_are_left_to_the_next_run()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var deployed = Deploy();
        var beside = Path.GetDirectoryName(deployed)!;
        var writable = File.GetUnixFileMode(beside);
        using (new SwapLanes(deployed, Path.Combine(root, "results"), 1))
        {
            // 親に書けない間は、写しの directory そのものを消せない
            File.SetUnixFileMode(beside, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        File.SetUnixFileMode(beside, writable);
        await Assert.That(Beside(deployed)).Count().IsEqualTo(2);

        new SwapLanes(deployed, Path.Combine(root, "next"), 1).Dispose();

        await Assert.That(Beside(deployed)).IsEmpty();
    }

    /// <summary>一時 directory の除去</summary>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>テストの assembly 一つの配備</summary>
    private string Deploy()
    {
        var deployed = Directory
            .CreateDirectory(Path.Combine(root, "bin", "Debug", "net10.0"))
            .FullName;
        File.WriteAllText(Path.Combine(deployed, "Tests.dll"), "tests");
        return deployed;
    }

    /// <summary>配備の隣にあるもの</summary>
    private static string[] Beside(string deployed) =>
        [
            .. Directory
                .GetFileSystemEntries(Path.GetDirectoryName(deployed)!)
                .Where(entry => entry != deployed),
        ];
}
