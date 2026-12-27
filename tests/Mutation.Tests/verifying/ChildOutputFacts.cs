using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>子 process の出力から求めた行の収集の検査</summary>
public sealed class ChildOutputFacts
{
    /// <summary>末尾を超える出力でも、求めた行を出力順に全て集め、上限を超えたら全てとは言わないこと</summary>
    /// <param name="noise">求めた行の後に出す行の数</param>
    /// <param name="wanted">求める行の数</param>
    /// <param name="complete">全てを集めたと言えるか</param>
    [Test]
    [Arguments(2_000, 3, true)]
    [Arguments(0, ChildOutputLines.Limit + 1, false)]
    public async Task Wanted_lines_are_kept_beyond_the_tail(int noise, int wanted, bool complete)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var script =
            $"i=0; while [ $i -lt {wanted} ]; do echo \"wanted $i\"; i=$((i+1)); done; i=0; while [ $i -lt {noise} ]; do echo noise-noise-noise-noise; i=$((i+1)); done";
        var exit = await ChildProcesses.RunAsync(
            ["/bin/sh", "-c", script],
            Path.GetTempPath(),
            new RunLimits(Patience.Limit),
            null,
            CancellationToken.None,
            line => line.StartsWith("wanted ", StringComparison.Ordinal)
        );

        await Assert.That(exit.ExitCode).IsEqualTo(0);
        await Assert.That(exit.Kept is not null).IsEqualTo(complete);
        if (complete)
        {
            await Assert.That(exit.OutputTail).DoesNotContain("wanted");
            await Assert
                .That(exit.Kept!)
                .IsEquivalentTo(
                    ["wanted 0", "wanted 1", "wanted 2"],
                    TUnit.Assertions.Enums.CollectionOrdering.Matching
                );
        }
    }
}
