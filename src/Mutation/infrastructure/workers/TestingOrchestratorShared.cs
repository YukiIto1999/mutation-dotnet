using System.Collections.Concurrent;
using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public sealed partial class TestingOrchestrator
{
    /// <summary>共有実行後の worker の継続可否の決定</summary>
    /// <param name="client">指示を送る共有 worker</param>
    /// <param name="plan">共有実行する変異とテスト列の計画</param>
    /// <param name="isolated">新規 process で再判定する計画の追加先</param>
    /// <param name="tally">確定した判定と worker 再起動の集計先</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>後続の共有実行に使う worker または再起動が必要な場合の不在</returns>
    private async Task<WorkerClient?> RunSharedAsync(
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
        var request = new WorkerRequest.Run(plan.MutantId.Value, order.Select(roster.Id).ToArray(), HitLimits.For(roster, order), detectionMatrix);
        var exchange = await client.SendAsync(request, deadlines.For(budget), cancellation).ConfigureAwait(false);
        var elapsedMs = clock.GetElapsedTime(started).TotalMilliseconds;
        if (cancellation.IsCancellationRequested)
        {
            client.Dispose();
            tally.Abandon(plan, new UnjudgedCause.Interrupted());
            return null;
        }

        var settled = VerdictInterpretation.Settle(exchange, client.HasExited);
        if (exchange.Response is WorkerResponse.RunCompleted observed && !IsUnreached(observed, settled) && observed.Outcome != WorkerContract.OutcomeHitLimit)
        {
            settled = RunEvidence.Judge(exchange, client.HasExited, new RunExpectation(request.TestIds, detectionMatrix, false));
        }

        if (exchange.Response is not WorkerResponse.RunCompleted completed)
        {
            client.Dispose();
            tally.CountRestart();
            if (exchange is { Response: WorkerResponse.Failed or null, DeadlineExpired: false, EvidenceFailure: null })
            {
                // 失敗の応答は、活性化の下で data source の列挙が変わり要求したテストが消えたか、process 内に残った状態が実行を壊した疑いがある。
                // 応答の喪失は、変異か process 内に残った状態が worker を落とした疑いがある。
                // どちらも変異の下で名簿を発見し直す新規 process で確かめ直す
                isolated.Enqueue(plan with { Execution = plan.Execution.ToIsolated() });
                return null;
            }

            await RecordLostRunAsync(plan, exchange, settled, elapsedMs, tally, cancellation).ConfigureAwait(false);
            return null;
        }

        return SettleCompleted(client, plan, completed, settled, elapsedMs, isolated, tally);
    }

}
