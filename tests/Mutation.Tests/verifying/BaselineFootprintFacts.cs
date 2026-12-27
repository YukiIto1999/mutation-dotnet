using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>基準観測に残す worker の常駐メモリの最大の検査</summary>
public sealed class BaselineFootprintFacts
{
    /// <summary>worker を二つに分ける最小の件数</summary>
    private const int TestCount = 16;

    /// <summary>分担した worker の合計でも最後の値でもなく、一つの worker の最大であること</summary>
    /// <param name="first">一つ目の分担を担う worker の常駐メモリ</param>
    /// <param name="second">二つ目の分担を担う worker の常駐メモリ</param>
    [Test]
    [Arguments(300, 500)]
    [Arguments(500, 300)]
    public async Task The_baseline_keeps_the_largest_footprint_of_a_single_worker(
        long first,
        long second
    )
    {
        var tests = Enumerable.Range(0, TestCount).Select(test => $"test-{test:D2}").ToArray();
        using var run = ScriptedWorkerRun.WithScriptedMemory(
            null,
            call =>
                call.TestIds switch
                {
                    [var test, ..] => test == tests[0] ? first : second,
                    [] => 1,
                },
            [],
            [
                ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(tests)),
                .. tests.Select(test =>
                    ScriptedWorkerRun.BaselineAnswer(
                        new WorkerTestResult(test, test, 1, WorkerContract.StatusPassed, [], 0, [])
                    )
                ),
            ]
        );

        var execution = await run.BaselineAsync(concurrency: 2);

        await Assert
            .That(
                execution
                    .Calls.Where(call => call.Request == WorkerCall.BaselineRequest)
                    .Select(call => call.Pid)
                    .Distinct()
                    .Count()
            )
            .IsEqualTo(2);
        await Assert.That(execution.Outcome.IsFailed(out _, out var profile)).IsFalse();
        await Assert.That(profile?.HostPeakBytes).IsEqualTo(500L);
    }
}
