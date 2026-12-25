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
            var parents = await Task.WhenAll(Enumerable.Range(0, lanes.Count).Select(_ => lanes.UseAsync(async lane =>
            {
                Directory.CreateDirectory(lane.Results);
                await Task.Yield();
                return Path.GetDirectoryName(lane.Output);
            })));

            await Assert.That(parents).IsEquivalentTo([Path.GetDirectoryName(deployed), Path.GetDirectoryName(deployed)]);
            await Assert.That(Beside(deployed)).Count().IsEqualTo(3);
        }

        await Assert.That(Beside(deployed)).IsEmpty();
        await Assert.That(Directory.Exists(results)).IsFalse();
    }

    /// <summary>次の走行が、強制終了した走行の写しだけを消し、使用中の写し、名前の始まりが同じ別の出力、配備は残すこと</summary>
    [Test]
    public async Task Only_lanes_of_a_run_that_died_are_swept()
    {
        var deployed = Deploy();
        using var used = new SwapLanes(deployed, Path.Combine(root, "used"), 1);
        var output = await used.UseAsync(lane => Task.FromResult(lane.Output));
        var abandoned = deployed + ".mutation-0badc0de";
        Directory.CreateDirectory(Path.Combine(abandoned + "-0", "data"));
        await File.WriteAllTextAsync(abandoned + ".lock", "");
        var other = Directory.CreateDirectory(deployed + ".other").FullName;

        using var next = new SwapLanes(deployed, Path.Combine(root, "next"), 1);

        await Assert.That(Beside(deployed)).DoesNotContain(entry => entry.StartsWith(abandoned, StringComparison.Ordinal));
        await Assert.That(File.Exists(Path.Combine(output, "Tests.dll"))).IsTrue();
        await Assert.That(Directory.Exists(other)).IsTrue();
        await Assert.That(File.Exists(Path.Combine(deployed, "Tests.dll"))).IsTrue();
    }

    /// <summary>一時 directory の除去</summary>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>テストの assembly 一つの配備</summary>
    private string Deploy()
    {
        var deployed = Directory.CreateDirectory(Path.Combine(root, "bin", "Debug", "net10.0")).FullName;
        File.WriteAllText(Path.Combine(deployed, "Tests.dll"), "tests");
        return deployed;
    }

    /// <summary>配備の隣にあるもの</summary>
    private static string[] Beside(string deployed) =>
        [.. Directory.GetFileSystemEntries(Path.GetDirectoryName(deployed)!).Where(entry => entry != deployed)];
}
