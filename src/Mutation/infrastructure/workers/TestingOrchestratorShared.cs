using System.Collections.Concurrent;
using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>共有 worker での実行</summary>
public sealed partial class TestingOrchestrator
{
    /// <summary>一 lane での、共有実行の計画がなくなるまでの worker の起動と実行</summary>
    /// <remarks>上限を超えた変異の確かめは新規 worker の入場を待つので、共有 worker の枠を返してから始める。持ったまま待つと、lane どうしが互いの枠を待ち合う</remarks>
    private async Task ShareAsync(
        ConcurrentQueue<MutantPlan> shared,
        ConcurrentQueue<MutantPlan> isolated,
        RunTally tally,
        CancellationToken cancellation
    )
    {
        while (
            !cancellation.IsCancellationRequested
            && !shared.IsEmpty
            && await admission.EnterAsync(cancellation).ConfigureAwait(false)
        )
        {
            MutantPlan? exceeded;
            try
            {
                exceeded = await HostAsync(shared, isolated, tally, cancellation)
                    .ConfigureAwait(false);
            }
            finally
            {
                admission.Exit();
            }

            if (exceeded is not null)
            {
                RecordIsolated(
                    exceeded,
                    await adjudication
                        .AdjudicateAsync(exceeded, cancellation)
                        .ConfigureAwait(false),
                    tally,
                    cancellation
                );
            }
        }
    }

    /// <summary>共有 worker 一つの起動から、計画がなくなるか使い続けられなくなるまでの実行</summary>
    /// <returns>上限を超えた変異。変異による超過かを確かめてから記録する。なければ不在</returns>
    private async Task<MutantPlan?> HostAsync(
        ConcurrentQueue<MutantPlan> shared,
        ConcurrentQueue<MutantPlan> isolated,
        RunTally tally,
        CancellationToken cancellation
    )
    {
        if (!shared.TryDequeue(out var plan))
        {
            return null;
        }

        using var client = await WorkerClient.StartAsync(launch).ConfigureAwait(false);
        var init = await client
            .SendAsync(WorkerRequests.Init(launch), TimeSpan.FromMinutes(2), cancellation)
            .ConfigureAwait(false);
        if (init.Response is not WorkerResponse.Opened)
        {
            RecordStartFailure(plan, VerdictInterpretation.InitFailure(init), tally, cancellation);
            return null;
        }

        SharedRun run;
        do
        {
            run = await RunSharedAsync(client, plan, isolated, tally, cancellation)
                .ConfigureAwait(false);
        } while (
            run.Reusable && !cancellation.IsCancellationRequested && shared.TryDequeue(out plan)
        );

        return run.Exceeded;
    }

    /// <summary>共有 worker を開けなかった計画の記録。変異は検出に数えず、判定を確かめられなかった未判定にする。取り消しで開けなかったときは結果を採らない</summary>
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

        tally.Record(
            plan,
            new MutantVerdict.Unjudged(failure),
            0,
            0,
            isolated: false,
            Row(plan.Execution.ResidentSlice.TestOrder, null)
        );
    }

    /// <summary>共有 worker での一計画の実行と記録と、worker の継続可否の決定</summary>
    /// <param name="client">指示を送る共有 worker</param>
    /// <param name="plan">共有実行する変異とテスト列の計画</param>
    /// <param name="isolated">新規 process で再判定する計画の追加先</param>
    /// <param name="tally">確定した判定と worker 再起動の集計先</param>
    /// <param name="cancellation">取り消しの要求</param>
    private async Task<SharedRun> RunSharedAsync(
        WorkerClient client,
        MutantPlan plan,
        ConcurrentQueue<MutantPlan> isolated,
        RunTally tally,
        CancellationToken cancellation
    )
    {
        var (order, budget) = plan.Execution.ResidentSlice;
        var clock = launch.Timing.Clock;
        var started = clock.GetTimestamp();
        var request = new WorkerRequest.Run(
            plan.MutantId.Value,
            order.Select(roster.Id).ToArray(),
            HitLimits.For(roster, order),
            detectionMatrix
        );
        var exchange = await client
            .SendAsync(request, deadlines.For(budget), cancellation)
            .ConfigureAwait(false);
        var elapsedMs = clock.GetElapsedTime(started).TotalMilliseconds;
        if (cancellation.IsCancellationRequested)
        {
            tally.Abandon(plan, new UnjudgedCause.Interrupted());
            return new SharedRun(Reusable: false);
        }

        var settled = RunEvidence.Judge(
            exchange,
            client.HasExited,
            new RunExpectation(request.TestIds, detectionMatrix, false)
        );
        var reusable = false;
        if (exchange.Completed is { } completed)
        {
            reusable = SettleCompleted(plan, completed, settled, elapsedMs, isolated, tally);
        }
        else if (
            exchange is
            { Response: WorkerResponse.Failed or null, Overrun: null, EvidenceFailure: null }
        )
        {
            // 失敗の応答は、活性化の下で data source の列挙が変わり要求したテストが消えたか、process 内に残った状態が実行を壊した疑いがある。
            // 応答の喪失は、変異か process 内に残った状態が worker を落とした疑いがある。
            // どちらも変異の下で名簿を発見し直す新規 process で確かめ直す
            isolated.Enqueue(plan with { Execution = plan.Execution.ToIsolated() });
        }
        else if (exchange.Overrun is null)
        {
            tally.Record(
                plan,
                settled,
                0,
                elapsedMs,
                isolated: false,
                Row(order, exchange.Response)
            );
        }

        if (!reusable)
        {
            tally.CountRestart();
        }

        return new SharedRun(reusable, exchange.Overrun is null ? null : plan);
    }

    /// <summary>応答を得た共有実行の、確定か再判定への回しか、worker の継続可否の決定</summary>
    /// <remarks>
    /// 新規 process で確かめ直すのは、テストの観測が判定を裏付けなかった run と、活性の変異の枝へ一度も入らなかった run
    /// 先行する検査が process 内に残した状態(memo、遅延初期化、static cache)が、観測を欠けさせたか、変異の経路を飛ばした疑いがある
    /// </remarks>
    /// <returns>後続の共有実行に同じ worker を使えるなら真</returns>
    private bool SettleCompleted(
        MutantPlan plan,
        WorkerResponse.RunCompleted completed,
        MutantVerdict settled,
        double elapsedMs,
        ConcurrentQueue<MutantPlan> isolated,
        RunTally tally
    )
    {
        var order = plan.Execution.ResidentSlice.TestOrder;
        if (settled is MutantVerdict.Unjudged || completed.Reached == false)
        {
            isolated.Enqueue(plan with { Execution = plan.Execution.ToIsolated() });
            return settled is MutantVerdict.Survived;
        }

        tally.Record(
            plan,
            settled,
            completed.ExecutedTests ?? order.Count,
            elapsedMs,
            isolated: false,
            Row(order, completed)
        );
        return true;
    }

    /// <summary>共有 worker での一計画の実行の後の扱い</summary>
    /// <param name="Reusable">後続の共有実行に同じ worker を使えるか</param>
    /// <param name="Exceeded">上限を超えた変異。超えなければ不在</param>
    private readonly record struct SharedRun(bool Reusable, MutantPlan? Exceeded = null);
}
