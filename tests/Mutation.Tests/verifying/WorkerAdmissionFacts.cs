using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>実測したメモリによる新規 host の起動の待たせと、その実測の読み取りの検査</summary>
public sealed class WorkerAdmissionFacts
{
    /// <summary>動く host が無ければ必ず起動し、使えるメモリを測れない機では止めず、測れる機では必要量が分かり足りるときだけ重ねること</summary>
    /// <param name="running">動いている host の数</param>
    /// <param name="available">使えるメモリ。測れなければ負</param>
    /// <param name="peak">host 一つ分の必要量。まだ分からなければ負</param>
    /// <param name="admits">起動を認めるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(0, 10L, -1L, true)]
    [Arguments(0, 1L, 100L, true)]
    [Arguments(1, -1L, -1L, true)]
    [Arguments(1, 100L, -1L, false)]
    [Arguments(1, 150L, 100L, false)]
    [Arguments(1, 200L, 100L, true)]
    [Arguments(2, 250L, 100L, false)]
    [Arguments(1, 99L, 100L, false)]
    public async Task Lanes_overlap_only_with_measured_room(int running, long available, long peak, bool admits)
    {
        var verdict = WorkerLanes.Admits(running, available < 0 ? null : available, peak < 0 ? null : peak);

        await Assert.That(verdict).IsEqualTo(admits);
    }

    /// <summary>同時に入場を求めても、必要量が分からない間は一つずつしか入場させず、出た枠を次に渡すこと</summary>
    [Test]
    public async Task Concurrent_entrants_are_admitted_one_at_a_time_until_a_footprint_is_known()
    {
        using var admission = new MemoryAdmission(() => 1L << 40, _ => null);
        using var stop = new CancellationTokenSource();

        var entrants = Enumerable.Range(0, 4).Select(_ => admission.EnterAsync(stop.Token)).ToArray();
        try
        {
            var first = await Task.WhenAny(entrants).WaitAsync(TimeSpan.FromSeconds(30));
            var waiting = entrants.Where(entrant => !entrant.IsCompleted).ToArray();
            await Assert.That(await first).IsTrue();
            await Assert.That(waiting.Length).IsEqualTo(3);
            admission.Exit();
            var second = await Task.WhenAny(waiting).WaitAsync(TimeSpan.FromSeconds(30));
            await Assert.That(await second).IsTrue();
        }
        finally
        {
            await stop.CancelAsync();
        }
        var outcomes = await Task.WhenAll(entrants);

        await Assert.That(outcomes.Count(entered => entered)).IsEqualTo(2);
    }

    /// <summary>run を終えた host の測定の後は、空きが必要量に足りる間だけ重ねて入場させること</summary>
    [Test]
    public async Task A_finished_host_footprint_lets_hosts_overlap_while_memory_suffices()
    {
        var free = 250L;
        using var admission = new MemoryAdmission(() => Volatile.Read(ref free), _ => 100L);

        await Assert.That(await admission.EnterAsync(CancellationToken.None)).IsTrue();
        using (var host = admission.Sample(processId: 1))
        {
            host.Ran();
        }
        await Assert.That(admission.HostPeakBytes).IsEqualTo(100L);
        await Assert.That(await admission.EnterAsync(CancellationToken.None)).IsTrue();

        Volatile.Write(ref free, 50L);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        await Assert.That(await admission.EnterAsync(cancellation.Token)).IsFalse();
    }

    /// <summary>run の応答まで終えなかった host は、常駐メモリが膨らんでいても必要量に入れず、後の host の起動を絞らないこと</summary>
    [Test]
    public async Task A_host_that_never_finished_its_run_does_not_set_the_footprint()
    {
        var runawayMeasured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var admission = new MemoryAdmission(() => 1000L, processId =>
        {
            if (processId == 1)
            {
                return 100L;
            }

            runawayMeasured.TrySetResult();
            return 10_000L;
        });

        using (admission.Sample(processId: 2))
        {
            await runawayMeasured.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        using (var finished = admission.Sample(processId: 1))
        {
            finished.Ran();
        }

        await Assert.That(admission.HostPeakBytes).IsEqualTo(100L);
        await Assert.That(await admission.EnterAsync(CancellationToken.None)).IsTrue();
        await Assert.That(admission.TryEnter()).IsTrue();
    }

    /// <summary>先に起動した worker が枠を占めていても、今の計画の別の worker を待たせ続けず、止めた計画も順番が来れば検査すること</summary>
    [Test]
    public async Task A_worker_started_ahead_gives_its_room_to_the_current_mutant()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.IsolatedAnswer(1, new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)),
            ScriptedWorkerRun.IsolatedAnswer(2, new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)));
        using var isolations = new IsolationRuns(run.Launch, new TestRoster(["W.A"], [1]), detectionMatrix: false, RunDeadlines.Standard, lanes: 1,
            new MemoryAdmission(() => 1000L, _ => null));
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ahead = Isolated(2);

        isolations.Prepare(ahead, patience.Token);
        var current = await isolations.RunAsync(Isolated(1), patience.Token);
        var later = await isolations.RunAsync(ahead, patience.Token);

        await Assert.That(current.Verdict).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(later.Verdict).IsEqualTo(new MutantVerdict.Survived());

        static MutantPlan Isolated(int mutantId) => new(new MutantId(mutantId), new MutantExecution.Isolated([new TestIndex(0)], 30_000));
    }

    /// <summary>メモリを待つ間の取り消しでは検査せず、続く計画が起動できるよう同時実行の枠を返すこと</summary>
    [Test]
    public async Task Cancelled_memory_waits_leave_the_lane_available()
    {
        using var run = new ScriptedWorkerRun(ScriptedWorkerRun.IsolatedAnswer(1,
            new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)));
        var admission = new MemoryAdmission(() => 1000L, _ => null);
        using var isolations = new IsolationRuns(run.Launch, new TestRoster(["W.A"], [1]), false, run.Deadlines, 1, admission);
        var plan = new MutantPlan(new MutantId(1), new MutantExecution.Isolated([new(0)], 30_000));
        await Assert.That(admission.TryEnter()).IsTrue();
        for (var i = 0; i < 2; i++)
        {
            using var stop = new CancellationTokenSource();
            var waiting = isolations.RunAsync(plan, stop.Token);
            await stop.CancelAsync();

            await Assert.That((await waiting).Verdict).IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()));
        }

        admission.Exit();
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var next = await isolations.RunAsync(plan, patience.Token);
        await Assert.That(next.Verdict).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>先行起動した worker の初期化が中断しても process を残さず、後の計画は検査できること</summary>
    [Test]
    public async Task Discarding_a_failed_initialization_releases_its_worker_and_admission()
    {
        using var run = new ScriptedWorkerRun(ScriptedWorkerRun.IsolatedAnswer(1,
            new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)));
        var timing = new FailedInitialization();
        using var isolations = new IsolationRuns(run.Launch with { Timing = timing }, new TestRoster(["W.A"], [1]), false,
            run.Deadlines, 1, new MemoryAdmission(() => 1000L, _ => null));
        var plan = new MutantPlan(new MutantId(1), new MutantExecution.Isolated([new(0)], 30_000));

        isolations.Prepare(plan, CancellationToken.None);
        await isolations.DiscardStagedAsync();

        await Assert.That(ScriptedWorkerRun.IsRunning(timing.FailedWorker)).IsFalse();
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var next = await isolations.RunAsync(plan, patience.Token);
        await Assert.That(next.Verdict).IsEqualTo(new MutantVerdict.Survived());
    }

    private sealed class FailedInitialization : WorkerTiming
    {
        public int FailedWorker { get; private set; }

        public override async Task<string?> WaitAsync(Task<string?> response, int processId, int sequence, TimeSpan timeout, CancellationToken cancellation)
        {
            var answer = await response.WaitAsync(cancellation);
            if (FailedWorker != 0) return answer;

            FailedWorker = processId;
            throw new InvalidOperationException("initialization interrupted");
        }
    }

    /// <summary>使えるメモリを測れない機では、必要量が分からなくても同時に入場させること</summary>
    [Test]
    public async Task Without_a_memory_reading_entrants_are_not_held()
    {
        using var admission = new MemoryAdmission(() => null, _ => null);

        var admitted = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => admission.EnterAsync(CancellationToken.None)));

        await Assert.That(admitted.All(entered => entered)).IsTrue();
    }

    /// <summary>cgroup の上限までの残りに回収できる file cache を足し、上限の無い段は不在にすること</summary>
    [Test]
    public async Task Cgroup_headroom_counts_reclaimable_cache_and_skips_unlimited_levels()
    {
        await Assert.That(HostMemory.Headroom("1000\n", "900\n", "anon 800\ninactive_file 50\n")).IsEqualTo(150L);
        await Assert.That(HostMemory.Headroom("max\n", "900\n", null)).IsNull();
        await Assert.That(HostMemory.Headroom("100\n", "900\n", null)).IsEqualTo(0L);
    }

    /// <summary>/proc/meminfo の MemAvailable と /proc/self/cgroup の v2 の path を読み、無ければ不在にすること</summary>
    [Test]
    public async Task Proc_readings_parse_the_available_memory_and_the_unified_cgroup()
    {
        await Assert.That(HostMemory.MemAvailable("MemTotal: 2048 kB\nMemAvailable:    1024 kB\n")).IsEqualTo(1024L * 1024);
        await Assert.That(HostMemory.MemAvailable("MemTotal: 2048 kB\n")).IsNull();
        await Assert.That(HostMemory.UnifiedPath("12:memory:/legacy\n0::/user.slice/run.scope\n")).IsEqualTo("/user.slice/run.scope");
        await Assert.That(HostMemory.UnifiedPath("12:memory:/legacy\n")).IsNull();
    }
}
