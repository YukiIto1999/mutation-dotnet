using System.Collections.Concurrent;
using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

public sealed partial class TestingOrchestrator
{
    /// <summary>直列の対照で観測した順と被覆(証明付きの計画を渡すなら必須)</summary>
    public WalkBasis? Walk { get; init; }

    /// <summary>順をたどって証明付き共有実行の計画を確定し証明できない変異を新規 process での検査に回す処理</summary>
    /// <remarks>
    /// 取り消しを受けたら未決の変異は結果を採らない扱い
    /// 順をたどれなければ未決の変異は新規 process での検査に回す対象
    /// walker を複数にすると計画を被覆テストの数で均した組に分けてそれぞれが全ての単位を自分の worker でたどる方式
    /// </remarks>
    /// <param name="plans">証明付きの実行形を持つ計画</param>
    /// <param name="isolated">新規 process で検査する計画の追加先</param>
    /// <param name="tally">確定した判定と worker 再起動の集計先</param>
    /// <param name="walkers">入場を認められて同時にたどる worker の数(たどり終えたら枠を返却)</param>
    /// <param name="cancellation">取り消しの要求</param>
    private async Task WalkAsync(
        MutantPlan[] plans,
        ConcurrentQueue<MutantPlan> isolated,
        RunTally tally,
        int walkers,
        CancellationToken cancellation
    )
    {
        if (plans.Length == 0)
        {
            return;
        }

        var basis =
            Walk
            ?? throw new InvalidOperationException(
                "証明付きの計画に、順をたどるための直列の対照の観測が無い"
            );
        var reasons = new ConcurrentDictionary<MutantId, string>();
        var meter = new WalkMeter(basis, progress);
        var walks = Partition(plans, walkers)
            .Select(group =>
            {
                var ledger = new WalkLedger(group, basis);
                return (
                    Ledger: ledger,
                    Walker: new CertifiedWalk(
                        launch,
                        basis,
                        ledger,
                        deadlines,
                        (plan, decision) =>
                            Settle(plan, decision, ledger, isolated, tally, reasons),
                        meter.Add(group)
                    )
                );
            })
            .ToArray();
        var obstacles = await Task.WhenAll(
                walks.Select(walk =>
                    Task.Run(() => walk.Walker.RunAsync(cancellation), CancellationToken.None)
                )
            )
            .ConfigureAwait(false);
        for (var w = 0; w < walks.Length; w++)
        {
            admission.Exit();
            Conclude(walks[w], obstacles[w], isolated, tally, reasons, cancellation);
        }

        if (!reasons.IsEmpty)
        {
            ReportIsolated(reasons);
        }
    }

    /// <summary>
    /// たどり終えた walker の作り直しの集計と未決のまま残った変異の扱い
    /// 取り消しなら結果を採らずたどれなければ新規 process での検査に回す扱い
    /// </summary>
    /// <param name="walk">walker とその台帳</param>
    /// <param name="obstacle">順をたどれなくなった理由(たどり終えれば不在)</param>
    /// <param name="isolated">新規 process で検査する計画の追加先</param>
    /// <param name="tally">確定した判定と worker 再起動の集計先</param>
    /// <param name="reasons">新規 process での検査に回した理由の記録先</param>
    /// <param name="cancellation">取り消しの要求</param>
    private static void Conclude(
        (WalkLedger Ledger, CertifiedWalk Walker) walk,
        string? obstacle,
        ConcurrentQueue<MutantPlan> isolated,
        RunTally tally,
        ConcurrentDictionary<MutantId, string> reasons,
        CancellationToken cancellation
    )
    {
        var (ledger, walker) = walk;
        for (var i = 0; i < walker.Restarts; i++)
        {
            tally.CountRestart();
        }

        if (cancellation.IsCancellationRequested)
        {
            tally.AbandonAll(ledger.Undecided());
        }
        else if (obstacle is not null)
        {
            var unwalked = new WalkDecision.Isolate($"the serial walk stopped: {obstacle}");
            foreach (var plan in ledger.Undecided())
            {
                Settle(plan, unwalked, ledger, isolated, tally, reasons);
            }
        }
    }

    /// <summary>新規 process での検査に回した理由ごとの変異の数の通知(変異の数が多い理由から順に配列)</summary>
    /// <param name="reasons">変異ごとに新規 process での検査に回した理由</param>
    private void ReportIsolated(ConcurrentDictionary<MutantId, string> reasons) =>
        progress(
            new RunProgress.WalkIsolated([
                .. reasons
                    .Values.GroupBy(reason => reason, StringComparer.Ordinal)
                    .Select(group => (Reason: group.Key, Count: group.Count()))
                    .OrderByDescending(entry => entry.Count)
                    .ThenBy(entry => entry.Reason, StringComparer.Ordinal),
            ])
        );

    /// <summary>
    /// 被覆テストの数の和が均等に近くなる計画の組
    /// 重い計画から最も軽い組へ入れる方式
    /// </summary>
    private static List<MutantPlan>[] Partition(MutantPlan[] plans, int walkers)
    {
        var groups = Enumerable.Range(0, walkers).Select(_ => new List<MutantPlan>()).ToArray();
        var loads = new int[groups.Length];
        foreach (var plan in plans.OrderByDescending(Load))
        {
            var lightest = Array.IndexOf(loads, loads.Min());
            groups[lightest].Add(plan);
            loads[lightest] += Load(plan);
        }

        return groups;
    }

    /// <summary>計画の重さとして数える被覆テストの数</summary>
    private static int Load(MutantPlan plan) =>
        ((MutantExecution.Certified)plan.Execution).Observers.Count;

    /// <summary>
    /// 決まった扱いの記録
    /// 証明できない変異は確定していた判定を取り下げて新規 process での検査に回す扱い
    /// </summary>
    private static void Settle(
        MutantPlan plan,
        WalkDecision decision,
        WalkLedger ledger,
        ConcurrentQueue<MutantPlan> isolated,
        RunTally tally,
        ConcurrentDictionary<MutantId, string> reasons
    )
    {
        var (elapsed, executed) = ledger.Effort(plan.MutantId);
        switch (decision)
        {
            case WalkDecision.Killed killed:
                tally.Record(
                    plan,
                    new MutantVerdict.Killed(killed.TestId),
                    executed,
                    elapsed,
                    isolated: false,
                    null
                );
                break;
            case WalkDecision.Survived:
                tally.Record(
                    plan,
                    new MutantVerdict.Survived(),
                    executed,
                    elapsed,
                    isolated: false,
                    null
                );
                break;
            case WalkDecision.Isolate unproven:
                tally.Withdraw(plan, elapsed, executed);
                reasons[plan.MutantId] = unproven.Reason;
                isolated.Enqueue(plan with { Execution = ledger.Fallback(plan) });
                break;
            case WalkDecision.Pending:
                break;
        }
    }
}
