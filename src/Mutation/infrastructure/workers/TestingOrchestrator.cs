using Mutation.Domain;
using Mutation.Application;
using System.Collections.Concurrent;

using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>worker 群への変異計画の分配と判定の回収</summary>
public sealed partial class TestingOrchestrator : IDisposable
{
    /// <summary>worker の起動情報</summary>
    private readonly WorkerLaunchPlan launch;

    /// <summary>連番順のテストの名簿</summary>
    private readonly TestRoster roster;

    /// <summary>進行を伝える通知先</summary>
    private readonly Action<RunProgress> progress;

    /// <summary>隔離 process での実行係</summary>
    private readonly IsolationRuns isolationRuns;

    /// <summary>変異ごとに全テストを実行し検出行列の行を残すか</summary>
    private readonly bool detectionMatrix;

    /// <summary>run 応答を待つ上限の決め方</summary>
    private readonly RunDeadlines deadlines;

    /// <summary>期限を超えた変異の、検出か競合による遅れかの確かめ</summary>
    private readonly TimeoutAdjudication adjudication;

    /// <summary>run の応答を返さず終了した変異の、検出かの確かめ</summary>
    private readonly CrashAdjudication crashes;

    /// <summary>同時に走らせる worker 数</summary>
    private readonly int lanes;

    /// <summary>分配に要る情報を束ねる構築</summary>
    /// <param name="launch">worker の起動情報</param>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="progress">進行を伝える通知先</param>
    /// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
    /// <param name="deadlines">run 応答を待つ上限の決め方</param>
    /// <param name="concurrency">同時に走らせる worker 数。1 未満は 1 にする</param>
    public TestingOrchestrator(
        WorkerLaunchPlan launch,
        TestRoster roster,
        Action<RunProgress> progress,
        bool detectionMatrix,
        RunDeadlines deadlines,
        int concurrency
    )
    {
        this.launch = launch;
        this.roster = roster;
        this.progress = progress;
        this.detectionMatrix = detectionMatrix;
        this.deadlines = deadlines;
        lanes = Math.Max(1, concurrency);
        isolationRuns = new IsolationRuns(launch, roster, detectionMatrix, deadlines, lanes, new MemoryAdmission());
        adjudication = new TimeoutAdjudication(isolationRuns, roster, detectionMatrix);
        crashes = new CrashAdjudication(isolationRuns, roster, detectionMatrix);
    }

    /// <inheritdoc />
    public void Dispose() => isolationRuns.Dispose();

    /// <summary>全計画の実行と、この呼び出し分に閉じた判定の集計</summary>
    /// <remarks>取り消しの要求を受けたら、実行中の変異は結果を採らず、残りの変異には取りかからない</remarks>
    /// <param name="plans">実行する変異計画の列</param>
    /// <param name="control">判定が確定するたびの通知先と取り消しの要求</param>
    /// <returns>変異ごとの判定と実行の記録。判定を確定できなかった変異は未判定</returns>
    public async Task<OrchestrationResult> ExecuteAsync(
        IReadOnlyList<MutantPlan> plans,
        ExecutionControl control
    )
    {
        var certified = plans.Where(p => p.Execution is MutantExecution.Certified).ToArray();
        var shared = new ConcurrentQueue<MutantPlan>(plans.Where(p => p.Execution is not (MutantExecution.Isolated or MutantExecution.Certified)));
        var isolated = new ConcurrentQueue<MutantPlan>(plans.Where(p => p.Execution is MutantExecution.Isolated));
        var tally = new RunTally(plans.Count, progress, control.Settled);
        progress(new RunProgress.ExecutionStarted(shared.Count + certified.Length, isolated.Count, lanes));
        var staging = lanes == 1;
        if (staging && isolated.TryPeek(out var first))
        {
            isolationRuns.Prepare(first, control.Cancellation);
        }

        await WalkAsync(certified, isolated, tally, lanes, control.Cancellation).ConfigureAwait(false);
        var running = Enumerable
            .Range(0, lanes)
            .Select(_ => Task.Run(() => LaneAsync(shared, isolated, staging, tally, control.Cancellation), CancellationToken.None))
            .ToArray();
        await Task.WhenAll(running).ConfigureAwait(false);
        await isolationRuns.DiscardStagedAsync().ConfigureAwait(false);
        tally.AbandonAll([.. shared, .. isolated]);
        return tally.Result();
    }

    /// <summary>一 lane の実行。共有ホストの計画を出し切ってからの隔離の計画の消化</summary>
    private async Task LaneAsync(
        ConcurrentQueue<MutantPlan> shared,
        ConcurrentQueue<MutantPlan> isolated,
        bool staging,
        RunTally tally,
        CancellationToken cancellation
    )
    {
        WorkerClient? client = null;
        while (!cancellation.IsCancellationRequested && shared.TryDequeue(out var plan))
        {
            UnjudgedCause.RunnerFailure? startFailure = null;
            if (client is null)
            {
                (client, startFailure) = await StartSharedAsync(cancellation).ConfigureAwait(false);
            }

            if (client is null)
            {
                RecordStartFailure(plan, startFailure!, tally, cancellation);
                continue;
            }

            client = await RunSharedAsync(client, plan, isolated, tally, cancellation).ConfigureAwait(false);
        }

        client?.Dispose();
        while (!cancellation.IsCancellationRequested && isolated.TryDequeue(out var plan))
        {
            await RunIsolatedAsync(plan, staging && isolated.TryPeek(out var next) ? next : null, tally, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>共有ホストの初期化と継続利用の可否の判定</summary>
    /// <returns>初期化済みの worker。初期化に失敗したときは不在と、その失敗の理由</returns>
    private async Task<(WorkerClient? Client, UnjudgedCause.RunnerFailure? Failure)> StartSharedAsync(
        CancellationToken cancellation
    )
    {
        var client = await WorkerClient.StartAsync(launch).ConfigureAwait(false);
        var init = await client.SendAsync(WorkerRequests.Init(launch), TimeSpan.FromMinutes(2), cancellation).ConfigureAwait(false);
        if (init.Response is not WorkerResponse.Opened)
        {
            client.Dispose();
            return (null, VerdictInterpretation.InitFailure(init));
        }

        return (client, null);
    }

    /// <summary>共有ホストを開けなかった計画の記録。変異は検出に数えず、判定を確かめられなかった未判定にする。取り消しで開けなかったときは結果を採らない</summary>
    private void RecordStartFailure(
        MutantPlan plan,
        UnjudgedCause.RunnerFailure failure,
        RunTally tally,
        CancellationToken cancellation
    )
    {
        if (cancellation.IsCancellationRequested)
        {
            tally.Abandon(plan, new UnjudgedCause.Interrupted());
            return;
        }

        tally.Record(plan, new MutantVerdict.Unjudged(failure), 0, 0, isolated: false, Row(plan.Execution.ResidentSlice.TestOrder, null));
    }

    /// <summary>応答を得た共有実行の、確定か再判定への回しか、worker の継続可否の決定</summary>
    private WorkerClient? SettleCompleted(
        WorkerClient client,
        MutantPlan plan,
        WorkerResponse.RunCompleted completed,
        MutantVerdict settled,
        double elapsedMs,
        ConcurrentQueue<MutantPlan> isolated,
        RunTally tally
    )
    {
        var order = plan.Execution.ResidentSlice.TestOrder;
        if (completed.Outcome == WorkerContract.OutcomeHitLimit)
        {
            isolated.Enqueue(plan with { Execution = plan.Execution.ToIsolated() });
            client.Dispose();
            tally.CountRestart();
            return null;
        }

        if (IsUnreached(completed, settled))
        {
            isolated.Enqueue(plan with { Execution = plan.Execution.ToIsolated() });
            if (settled is not MutantVerdict.Killed)
            {
                return client;
            }

            client.Dispose();
            tally.CountRestart();
            return null;
        }

        tally.Record(plan, settled, completed.ExecutedTests ?? order.Count, elapsedMs, isolated: false, Row(order, completed));
        return client;
    }

    /// <summary>検出行列を求める実行での run の応答からの行</summary>
    private DetectionRow? Row(IReadOnlyList<TestIndex> order, WorkerResponse? response) =>
        detectionMatrix ? DetectionRows.From(order, roster, response) : null;

    /// <summary>活性の変異の枝へ一度も入らずに出た生存か検出かの判定</summary>
    /// <remarks>先行する検査が process 内に残した状態(memo、遅延初期化、static cache)が変異の経路を飛ばすか、汚れた状態がテストを落とした疑いがあり、新規 process で確かめ直す</remarks>
    private static bool IsUnreached(WorkerResponse.RunCompleted completed, MutantVerdict settled) =>
        completed.Reached == false && settled is MutantVerdict.Survived or MutantVerdict.Killed;
}
