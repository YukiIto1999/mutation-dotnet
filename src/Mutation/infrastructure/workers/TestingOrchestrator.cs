using System.Collections.Concurrent;
using Mutation.Application;
using Mutation.Domain;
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

    /// <summary>メモリによる入場の管理(共有 worker と順をたどる worker と隔離 process に共通)</summary>
    private readonly MemoryAdmission admission;

    /// <summary>隔離 process での実行係</summary>
    private readonly IsolationRuns isolationRuns;

    /// <summary>変異ごとに全テストを実行し検出行列の行を残すか</summary>
    private readonly bool detectionMatrix;

    /// <summary>run 応答を待つ上限の決め方</summary>
    private readonly RunDeadlines deadlines;

    /// <summary>実行時間の期限か常駐メモリの上限を超えた変異について変異による超過かの確かめ</summary>
    private readonly TimeoutAdjudication adjudication;

    /// <summary>run の応答を返さず終了した変異について検出かの確かめ</summary>
    private readonly CrashAdjudication crashes;

    /// <summary>同時に走らせる worker 数</summary>
    private readonly int lanes;

    /// <summary>分配に要る情報を束ねる構築</summary>
    /// <param name="launch">worker の起動情報</param>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="progress">進行を伝える通知先</param>
    /// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
    /// <param name="deadlines">run 応答を待つ上限の決め方</param>
    /// <param name="concurrency">同時に走らせる worker 数(1 未満は 1 に設定)</param>
    /// <param name="admission">実測したメモリによる起動の待たせ(この分配が破棄)</param>
    public TestingOrchestrator(
        WorkerLaunchPlan launch,
        TestRoster roster,
        Action<RunProgress> progress,
        bool detectionMatrix,
        RunDeadlines deadlines,
        int concurrency,
        MemoryAdmission admission
    )
    {
        this.launch = launch;
        this.roster = roster;
        this.progress = progress;
        this.detectionMatrix = detectionMatrix;
        this.deadlines = deadlines;
        this.admission = admission;
        lanes = Math.Max(1, concurrency);
        isolationRuns = new IsolationRuns(
            launch,
            roster,
            detectionMatrix,
            deadlines,
            lanes,
            admission
        );
        adjudication = new TimeoutAdjudication(isolationRuns, roster, detectionMatrix);
        crashes = new CrashAdjudication(isolationRuns, roster, detectionMatrix);
    }

    /// <inheritdoc />
    public void Dispose() => isolationRuns.Dispose();

    /// <summary>全計画の実行とこの呼び出し分に閉じた判定の集計</summary>
    /// <remarks>取り消しの要求を受けたら実行中の変異の結果を採らず残りの変異には取りかからない処理</remarks>
    /// <param name="plans">実行する変異計画の列</param>
    /// <param name="control">判定が確定するたびの通知先と取り消しの要求</param>
    /// <returns>
    /// 変異ごとの判定と実行の記録
    /// 判定を確定できなかった変異は未判定
    /// </returns>
    public async Task<OrchestrationResult> ExecuteAsync(
        IReadOnlyList<MutantPlan> plans,
        ExecutionControl control
    )
    {
        var certified = plans.Where(p => p.Execution is MutantExecution.Certified).ToArray();
        var shared = new ConcurrentQueue<MutantPlan>(
            plans.Where(p =>
                p.Execution is not (MutantExecution.Isolated or MutantExecution.Certified)
            )
        );
        var isolated = new ConcurrentQueue<MutantPlan>(
            plans.Where(p => p.Execution is MutantExecution.Isolated)
        );
        var tally = new RunTally(plans.Count, progress, control.Settled);
        progress(
            new RunProgress.ExecutionStarted(shared.Count + certified.Length, isolated.Count, lanes)
        );
        var walkers = Admitted(Math.Min(lanes, certified.Length));
        var staging = lanes == 1;
        if (staging && isolated.TryPeek(out var first))
        {
            isolationRuns.Prepare(first, control.Cancellation);
        }

        await WalkAsync(certified, isolated, tally, walkers, control.Cancellation)
            .ConfigureAwait(false);
        var running = Enumerable
            .Range(0, lanes)
            .Select(_ =>
                Task.Run(
                    () => LaneAsync(shared, isolated, staging, tally, control.Cancellation),
                    CancellationToken.None
                )
            )
            .ToArray();
        await Task.WhenAll(running).ConfigureAwait(false);
        await isolationRuns.DiscardStagedAsync().ConfigureAwait(false);
        tally.AbandonAll([.. shared, .. isolated]);
        return tally.Result();
    }

    /// <summary>順をたどる worker のうち待たずに入場できた数(計画があれば一つは入場可能)</summary>
    /// <param name="wanted">望む数</param>
    private int Admitted(int wanted)
    {
        var admitted = 0;
        while (admitted < wanted && admission.TryEnter())
        {
            admitted++;
        }

        return admitted;
    }

    /// <summary>
    /// 一 lane の実行
    /// 共有実行の計画を出し切ってからの隔離の計画の消化
    /// </summary>
    private async Task LaneAsync(
        ConcurrentQueue<MutantPlan> shared,
        ConcurrentQueue<MutantPlan> isolated,
        bool staging,
        RunTally tally,
        CancellationToken cancellation
    )
    {
        await ShareAsync(shared, isolated, tally, cancellation).ConfigureAwait(false);
        while (!cancellation.IsCancellationRequested && isolated.TryDequeue(out var plan))
        {
            await RunIsolatedAsync(
                    plan,
                    staging && isolated.TryPeek(out var next) ? next : null,
                    tally,
                    cancellation
                )
                .ConfigureAwait(false);
        }
    }

    /// <summary>検出行列を求める実行での run の応答からの行</summary>
    private DetectionRow? Row(IReadOnlyList<TestIndex> order, WorkerResponse? response) =>
        detectionMatrix ? DetectionRows.From(order, roster, response) : null;
}
