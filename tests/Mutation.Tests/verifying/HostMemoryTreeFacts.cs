using System.Diagnostics;
using Mutation.Infrastructure.Workers;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>worker の常駐メモリを、worker が起こした子孫の process まで含めて数える検査</summary>
/// <remarks>MTP の worker はテスト host を子孫に持つ。子孫を数え落とすと、空きメモリに対して worker を入れすぎる</remarks>
public sealed class HostMemoryTreeFacts
{
    /// <summary>孫の常駐を含めたと言える下限。孫は 32 MB を抱え、子と根の shell は数 MB しか持たない</summary>
    private const long CountedBytes = 24_000_000;

    /// <summary>大きな文字列を抱えた孫を起こす子を、根が起こす shell の台本</summary>
    private const string Root = """sh -c "$1" sh "$2" & wait""";

    /// <summary>孫を起こして待つ子の台本</summary>
    private const string Child = """sh -c "$1" & wait""";

    /// <summary>32 MB の文字列を抱えたまま眠る孫の台本。末尾の : で sleep への置き換えを避け、抱えた文字列を残す</summary>
    private const string Grandchild = """x=$(head -c 32000000 /dev/zero | tr '\000' a); echo ready; sleep 60; :""";

    /// <summary>根の常駐メモリに、子の先の孫が抱えた常駐メモリまで足すこと</summary>
    /// <returns>process 木を起こして測る非同期検査</returns>
    [Test]
    public async Task Resident_memory_of_a_tree_includes_grandchildren()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var start = new ProcessStartInfo("/bin/sh")
        {
            ArgumentList = { "-c", Root, "sh", Child, Grandchild }, UseShellExecute = false, RedirectStandardOutput = true,
        };
        using var root = Process.Start(start)!;
        try
        {
            var ready = await root.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await Assert.That(ready).IsEqualTo("ready");

            await Assert.That(HostMemory.TreeResidentBytes(root.Id) ?? 0).IsGreaterThan(CountedBytes);
        }
        finally
        {
            root.Kill(entireProcessTree: true);
            await root.WaitForExitAsync();
        }
    }
}
