using System.Diagnostics;
using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>worker の常駐メモリの最大を worker が起こした子孫の process まで含めて数える検査</summary>
/// <remarks>
/// MTP の worker が子孫に持つテスト host
/// 子孫を数え落としたときの結果は空きメモリに対する worker の入れすぎ
/// </remarks>
public sealed class HostMemoryTreeFacts
{
    /// <summary>
    /// 孫の確保を含めたと言える下限
    /// 孫は 32 MB を確保し子と根の shell が持つのは数 MB だけ
    /// </summary>
    private const long CountedBytes = 24_000_000;

    /// <summary>子を起こす根の shell の台本(子が起こすのは大きな文字列を抱えた孫)</summary>
    private const string Root = """sh -c "$1" sh "$2" & wait""";

    /// <summary>孫を起こして待つ子の台本</summary>
    private const string Child = """sh -c "$1" & wait""";

    /// <summary>
    /// 32 MB の文字列を抱えたまま眠る孫の台本
    /// 末尾の : は sleep への置き換えを避けて抱えた文字列を残すためのもの
    /// </summary>
    private const string Holding =
        """x=$(head -c 32000000 /dev/zero | tr '\000' a); echo ready; sleep 600; :""";

    /// <summary>32 MB の文字列を手放してから眠る孫の台本</summary>
    private const string Released =
        """x=$(head -c 32000000 /dev/zero | tr '\000' a); x=; echo ready; sleep 600; :""";

    /// <summary>32 MB の文字列を抱えたまま子を起こして待つ根の台本(子は exec しない subshell)</summary>
    private const string Forking =
        """x=$(head -c 32000000 /dev/zero | tr '\000' a); (echo ready; sleep 600; :) & wait""";

    /// <summary>
    /// 別の thread にも現れる子を一度だけ数えること
    /// 読めない子と消えた task が他の観測を失わせないこと
    /// </summary>
    [Test]
    public async Task An_incomplete_process_tree_counts_each_readable_process_once()
    {
        var proc = Directory.CreateTempSubdirectory();
        try
        {
            var first = proc.CreateSubdirectory("1/task/1");
            var second = proc.CreateSubdirectory("1/task/2");
            await File.WriteAllTextAsync(Path.Join(proc.FullName, "1/status"), Status(peakKib: 5));
            await File.WriteAllTextAsync(Path.Join(first.FullName, "children"), "3 4 ");
            await File.WriteAllTextAsync(Path.Join(second.FullName, "children"), "3 ");
            await File.WriteAllTextAsync(
                Path.Join(proc.CreateSubdirectory("3").FullName, "status"),
                Status(peakKib: 7)
            );
            using var locked = File.Create(
                Path.Join(proc.CreateSubdirectory("4").FullName, "status")
            );

            await Assert.That(HostMemory.TreePeakBytes(1, proc.FullName)).IsEqualTo(12L * 1024);
            await Assert.That(HostMemory.TreePeakBytes(4, proc.FullName)).IsNull();
        }
        finally
        {
            proc.Delete(recursive: true);
        }
    }

    /// <summary>exec していない子は直接の親の最大を超えた分だけを足し exec を済ませた子は全て足すこと</summary>
    [Test]
    public async Task A_child_before_exec_adds_only_what_exceeds_its_direct_parent()
    {
        var proc = Directory.CreateTempSubdirectory();
        try
        {
            void Place(int id, int peakKib, long flags, string children)
            {
                var directory = proc.CreateSubdirectory($"{id}");
                var task = directory.CreateSubdirectory($"task/{id}");
                File.WriteAllText(Path.Join(directory.FullName, "status"), Status(peakKib));
                File.WriteAllText(
                    Path.Join(directory.FullName, "stat"),
                    $"{id} (a) 0 b) S 1 1 1 0 -1 {flags} 64 0 0 0\n"
                );
                File.WriteAllText(Path.Join(task.FullName, "children"), children);
            }

            Place(1, peakKib: 100, flags: 0x400000, "2 3 4 ");
            Place(2, peakKib: 100, flags: 0x400040, "");
            Place(3, peakKib: 130, flags: 0x400040, "");
            Place(4, peakKib: 7, flags: 0x400000, "5 ");
            Place(5, peakKib: 9, flags: 0x400040, "");

            await Assert
                .That(HostMemory.TreePeakBytes(1, proc.FullName))
                .IsEqualTo((100L + 0 + 30 + 7 + 2) * 1024);
        }
        finally
        {
            proc.Delete(recursive: true);
        }
    }

    /// <summary>根が fork で写した分を exec していない子の分として二重に数えないこと</summary>
    /// <returns>process 木を起こして測る非同期検査</returns>
    [Test]
    public async Task The_peak_of_a_tree_counts_what_a_fork_copied_only_once()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var start = new ProcessStartInfo("/bin/sh")
        {
            ArgumentList = { "-c", Forking },
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        using var root = Process.Start(start)!;
        try
        {
            var ready = await root.StandardOutput.ReadLineAsync().WaitAsync(Patience.Limit);
            await Assert.That(ready).IsEqualTo("ready");

            var children = HostMemory.TreePeakBytes(root.Id) - root.PeakWorkingSet64;
            await Assert.That(children ?? long.MaxValue).IsLessThan(CountedBytes);
        }
        finally
        {
            root.Kill(entireProcessTree: true);
            await root.WaitForExitAsync();
        }
    }

    /// <summary>最大と今の値を含む /proc の status の一部(今の値は最大未満)</summary>
    private static string Status(int peakKib) =>
        $"Name:\tsh\nVmPeak:\t    900 kB\nVmHWM:\t      {peakKib} kB\nVmRSS:\t      1 kB\nThreads:\t2\n";

    /// <summary>根の常駐メモリの最大に子の先の孫が確保した分まで足し測る前に手放した分も数えること</summary>
    /// <param name="grandchild">確保して合図してから眠る孫の台本</param>
    /// <returns>process 木を起こして測る非同期検査</returns>
    [Test]
    [Arguments(Holding)]
    [Arguments(Released)]
    public async Task The_peak_of_a_tree_includes_what_a_grandchild_allocated(string grandchild)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var start = new ProcessStartInfo("/bin/sh")
        {
            ArgumentList = { "-c", Root, "sh", Child, grandchild },
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        using var root = Process.Start(start)!;
        try
        {
            var ready = await root.StandardOutput.ReadLineAsync().WaitAsync(Patience.Limit);
            await Assert.That(ready).IsEqualTo("ready");

            await Assert.That(HostMemory.TreePeakBytes(root.Id) ?? 0).IsGreaterThan(CountedBytes);
        }
        finally
        {
            root.Kill(entireProcessTree: true);
            await root.WaitForExitAsync();
        }
    }
}
