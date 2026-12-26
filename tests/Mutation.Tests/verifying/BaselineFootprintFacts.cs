using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>基準観測に残す worker の常駐メモリの最大の検査</summary>
public sealed class BaselineFootprintFacts
{
    /// <summary>分担した worker の合計でも最後の値でもなく、一つの worker の最大であること</summary>
    /// <param name="first">一件目のテストを担う worker の常駐メモリ</param>
    /// <param name="second">二件目のテストを担う worker の常駐メモリ</param>
    [Test]
    [Arguments(300, 500)]
    [Arguments(500, 300)]
    public async Task The_baseline_keeps_the_largest_footprint_of_a_single_worker(long first, long second)
    {
        var footprints = new Dictionary<string, long>(StringComparer.Ordinal) { ["first"] = first, ["second"] = second };
        using var run = ScriptedWorkerRun.WithScriptedMemory(
            null,
            call => call.TestIds.Select(test => footprints[test]).DefaultIfEmpty(1).Max(),
            [],
            [
                ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered([.. footprints.Keys])),
                .. footprints.Keys.Select(test => ScriptedWorkerRun.BaselineAnswer(new WorkerTestResult(test, test, 1, true, [], 0, []))),
            ]);

        var execution = await run.BaselineAsync(footprints.Count);

        await Assert.That(execution.Outcome.IsFailed(out _, out var profile)).IsFalse();
        await Assert.That(profile?.HostPeakBytes).IsEqualTo(500L);
    }
}
