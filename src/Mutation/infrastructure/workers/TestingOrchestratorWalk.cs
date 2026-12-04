using System.Collections.Concurrent;
using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

public sealed partial class TestingOrchestrator
{
    /// <summary>直列の対照で観測した順と被覆。証明付き共有実行に使う</summary>
    public WalkBasis? Walk { get; init; }

    /// <summary>証明付き共有実行の計画を順をたどって確定し、証明できない変異を新規 process での検査に回す</summary>
    /// <remarks>取り消しを受けたら未決の変異は結果を採らない。順をたどれなければ未決の変異を新規 process での検査に回す</remarks>
    /// <param name="plans">証明付きの実行形を持つ計画</param>
    /// <param name="isolated">新規 process で検査する計画の追加先</param>
    /// <param name="tally">確定した判定と worker 再起動の集計先</param>
    /// <param name="cancellation">取り消しの要求</param>
    private async Task WalkAsync(MutantPlan[] plans, ConcurrentQueue<MutantPlan> isolated, RunTally tally, CancellationToken cancellation)
    {
        if (plans.Length == 0)
        {
            return;
        }

        if (Walk is not { } basis)
        {
            Isolate(plans, isolated);
            return;
        }

        var ledger = new WalkLedger(plans, basis.Order);
        var walk = new CertifiedWalk(launch, basis, ledger, deadlines, (plan, decision) => Settle(plan, decision, ledger, isolated, tally));
        var finished = await walk.RunAsync(cancellation).ConfigureAwait(false);
        for (var i = 0; i < walk.Restarts; i++)
        {
            tally.CountRestart();
        }

        if (cancellation.IsCancellationRequested)
        {
            tally.AbandonAll(ledger.Undecided());
            return;
        }

        if (!finished || ledger.Undecided().Count > 0)
        {
            Isolate(ledger.Undecided(), isolated);
        }
    }

    /// <summary>決まった扱いの記録。証明できない変異は新規 process での検査に回す</summary>
    private static void Settle(MutantPlan plan, WalkDecision decision, WalkLedger ledger, ConcurrentQueue<MutantPlan> isolated, RunTally tally)
    {
        var (elapsed, executed) = ledger.Effort(plan.MutantId);
        switch (decision)
        {
            case WalkDecision.Killed killed:
                tally.Record(plan, new MutantVerdict.Killed(killed.TestId), executed, elapsed, isolated: false, null);
                break;
            case WalkDecision.Survived:
                tally.Record(plan, new MutantVerdict.Survived(), executed, elapsed, isolated: false, null);
                break;
            case WalkDecision.Isolate:
                isolated.Enqueue(plan with { Execution = plan.Execution.ToIsolated() });
                break;
            case WalkDecision.Pending:
                break;
        }
    }

    /// <summary>新規 process で検査する計画への付け替え</summary>
    private static void Isolate(IEnumerable<MutantPlan> plans, ConcurrentQueue<MutantPlan> isolated)
    {
        foreach (var plan in plans)
        {
            isolated.Enqueue(plan with { Execution = plan.Execution.ToIsolated() });
        }
    }
}
