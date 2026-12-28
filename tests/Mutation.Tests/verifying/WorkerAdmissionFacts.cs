using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>実測したメモリによる host の起動の待たせの検査</summary>
public sealed class WorkerAdmissionFacts
{
    /// <summary>動く host が無ければ必ず起動し、使えるメモリか必要量を測れない機では止めず、測れる機では足りるときだけ重ねること</summary>
    /// <param name="running">動いている host の数</param>
    /// <param name="available">使えるメモリ。測れなければ負</param>
    /// <param name="peak">host 一つ分の必要量。測れなければ負</param>
    /// <param name="admits">起動を認めるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(0, 10L, -1L, true)]
    [Arguments(0, 1L, 100L, true)]
    [Arguments(1, -1L, -1L, true)]
    [Arguments(1, 100L, -1L, true)]
    [Arguments(1, 100L, 0L, true)]
    [Arguments(1, 150L, 100L, false)]
    [Arguments(1, 200L, 100L, true)]
    [Arguments(2, 250L, 100L, false)]
    [Arguments(1, 99L, 100L, false)]
    public async Task Lanes_overlap_only_with_measured_room(
        int running,
        long available,
        long peak,
        bool admits
    )
    {
        var verdict = WorkerLanes.Admits(
            running,
            available < 0 ? null : available,
            peak < 0 ? null : peak
        );

        await Assert.That(verdict).IsEqualTo(admits);
    }

    /// <summary>一つ分しか空きが無ければ、同時に入場を求めても一つずつしか入場させず、出た枠を次に渡すこと</summary>
    [Test]
    public async Task Concurrent_entrants_are_admitted_one_at_a_time_when_memory_holds_one_host()
    {
        using var admission = new MemoryAdmission(100L, () => 150L);
        using var stop = new CancellationTokenSource();

        var entrants = Enumerable
            .Range(0, 4)
            .Select(_ => admission.EnterAsync(stop.Token))
            .ToArray();
        try
        {
            var first = await Task.WhenAny(entrants).WaitAsync(Patience.Limit);
            var waiting = entrants.Where(entrant => !entrant.IsCompleted).ToArray();
            await Assert.That(await first).IsTrue();
            await Assert.That(waiting.Length).IsEqualTo(3);
            admission.Exit();
            var second = await Task.WhenAny(waiting).WaitAsync(Patience.Limit);
            await Assert.That(await second).IsTrue();
        }
        finally
        {
            await stop.CancelAsync();
        }
        var outcomes = await Task.WhenAll(entrants);

        await Assert.That(outcomes.Count(entered => entered)).IsEqualTo(2);
    }

    /// <summary>最初の host が終わる前から、空きが必要量に足りる間だけ重ねて入場させること</summary>
    [Test]
    public async Task Hosts_overlap_from_the_start_while_memory_suffices()
    {
        var free = 250L;
        using var admission = new MemoryAdmission(100L, () => Volatile.Read(ref free));

        await Assert.That(await admission.EnterAsync(CancellationToken.None)).IsTrue();
        await Assert.That(await admission.EnterAsync(CancellationToken.None)).IsTrue();

        Volatile.Write(ref free, 50L);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        await Assert.That(await admission.EnterAsync(cancellation.Token)).IsFalse();
    }

    /// <summary>メモリを待つ間の取り消しでは検査せず、続く計画が起動できるよう同時実行の枠を返すこと</summary>
    [Test]
    public async Task Cancelled_memory_waits_leave_the_lane_available()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
            )
        );
        var admission = new MemoryAdmission(1000L, () => 1000L);
        using var isolations = new IsolationRuns(
            run.Launch,
            new TestRoster(["W.A"], [1]),
            false,
            run.Deadlines,
            1,
            admission
        );
        var plan = new MutantPlan(new MutantId(1), new MutantExecution.Isolated([new(0)], 30_000));
        await Assert.That(admission.TryEnter()).IsTrue();
        for (var i = 0; i < 2; i++)
        {
            using var stop = new CancellationTokenSource();
            var waiting = isolations.RunAsync(plan, stop.Token);
            await stop.CancelAsync();

            await Assert
                .That((await waiting).Verdict)
                .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()));
        }

        admission.Exit();
        using var patience = new CancellationTokenSource(Patience.Limit);
        var next = await isolations.RunAsync(plan, patience.Token);
        await Assert.That(next.Verdict).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>使えるメモリを測れない機では、同時に入場させること</summary>
    [Test]
    public async Task Without_a_memory_reading_entrants_are_not_held()
    {
        using var admission = new MemoryAdmission(100L, () => null);

        var admitted = await Task.WhenAll(
            Enumerable.Range(0, 3).Select(_ => admission.EnterAsync(CancellationToken.None))
        );

        await Assert.That(admitted.All(entered => entered)).IsTrue();
    }
}
