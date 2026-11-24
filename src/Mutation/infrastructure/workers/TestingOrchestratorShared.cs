using System.Collections.Concurrent;
using System.Diagnostics;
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
        var stopwatch = Stopwatch.StartNew();
        var request = new WorkerRequest.Run(
            plan.MutantId.Value,
            order.Select(roster.Id).ToArray(),
            plan.Execution is MutantExecution.Independent ? long.MaxValue : HitLimits.For(roster, order),
            detectionMatrix
        ) { IndependenceFingerprint = (plan.Execution as MutantExecution.Independent)?.Fingerprint };
        var exchange = await client.SendAsync(request, deadlines.For(budget), cancellation).ConfigureAwait(false);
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
        if (request.IndependenceFingerprint is { } expected && (exchange.Response is not WorkerResponse.RunCompleted { Reached: true } proof
            || proof.IndependenceFingerprint != expected || settled is not (MutantVerdict.Killed or MutantVerdict.Survived)))
        {
            client.Dispose();
            isolated.Enqueue(plan with { Execution = plan.Execution.ToIsolated() });
            tally.CountRestart();
            return null;
        }
        if (exchange.Response is not WorkerResponse.RunCompleted completed)
        {
            client.Dispose();
            tally.CountRestart();
            await RecordLostRunAsync(plan, exchange, settled, stopwatch.Elapsed.TotalMilliseconds, tally, cancellation).ConfigureAwait(false);
            return null;
        }

        return SettleCompleted(client, plan, completed, settled, stopwatch.Elapsed.TotalMilliseconds, isolated, tally);
    }

}
