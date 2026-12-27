using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>子 process の木に課した常駐メモリの上限の検査</summary>
public sealed class ChildMemoryFacts
{
    /// <summary>子孫が課した常駐メモリの上限を超えて確保し続けたら、期限を待たずに木ごと止め、超えた上限と測った最大を終わり方に残すこと</summary>
    [Test]
    public async Task A_descendant_that_outgrows_the_memory_limit_stops_the_whole_tree()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        const long limit = 64L << 20;
        var directory = Directory.CreateTempSubdirectory("mutation-memory-child-");
        try
        {
            var marker = Path.Combine(directory.FullName, "child.stat");
            const string host = """
                /bin/sh -c 'cat "/proc/$$/stat" >"$0"; held=x; while :; do held="$held$held"; [ ${#held} -lt 134217728 ] || sleep 600; done' "$1" &
                wait
                """;

            var exit = await ChildProcesses.RunAsync(
                ["/bin/sh", "-c", host, "growing-host", marker],
                directory.FullName,
                new RunLimits(Patience.Limit, limit),
                null,
                CancellationToken.None
            );

            await Assert.That(exit.StartFailure).IsNull();
            await Assert.That(exit.Overrun).IsEqualTo(new Overrun.Memory(limit));
            await Assert.That(exit.ExitCode).IsNull();
            await Assert.That(exit.PeakBytes > limit).IsTrue();
            await Assert
                .That(await ChildStat.StillRunningAsync(await File.ReadAllTextAsync(marker)))
                .IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
