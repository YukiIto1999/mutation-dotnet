using Mutation.Domain;

namespace Mutation.Application;

public sealed partial class VerifyMutants
{
    /// <summary>実行で判定した変異の、全名簿を逆の順に並べた新規 process での判定し直しと、揺れた判定の未判定への置き換え</summary>
    /// <remarks>
    /// 検出 (Killed、Timeout) と未検出 (Survived) が二回の判定で食い違えば、変異の下でテストの結果が揺れたとみなして未判定にする。
    /// 判定し直しが runner の失敗などで確定しなければ、揺れの有無を確かめられないので未判定にする
    /// </remarks>
    /// <param name="request">判定確定に要る入力一式</param>
    /// <param name="schedule">全変異の計画</param>
    /// <param name="executed">一回目の実行の判定</param>
    /// <param name="journal">確定ごとの追記先</param>
    /// <returns>揺れた判定を未判定に置き換えた判定。指定が無ければ一回目のまま</returns>
    private async Task<OrchestrationResult> RecheckAsync(
        VerificationRequest request,
        SchedulingOutcome schedule,
        OrchestrationResult executed,
        IVerdictJournal journal
    )
    {
        if (!request.Execution.Recheck || request.Cancellation.IsCancellationRequested)
        {
            return executed;
        }

        var rechecks = schedule.Plans
            .Where(plan => Settled(executed.Verdicts.GetValueOrDefault(plan.MutantId)) is not null)
            .Select(plan => plan with { Execution = Reversed(plan.Execution.ToIsolated()) })
            .ToArray();
        if (rechecks.Length == 0)
        {
            return executed;
        }

        var second = await workerRuns
            .ExecuteAsync(
                request.Launch,
                request.Baseline,
                rechecks,
                WorkerLimit(request),
                detectionMatrix: false,
                _ => { },
                new ExecutionControl((_, _) => { }, request.Cancellation)
            )
            .ConfigureAwait(false);
        var changed = new Dictionary<MutantId, MutantVerdict>();
        foreach (var id in rechecks.Select(plan => plan.MutantId))
        {
            if (Compared(executed.Verdicts[id], second.Verdicts.GetValueOrDefault(id)) is { } unstable)
            {
                changed[id] = unstable;
                journal.Append(id, unstable);
            }
        }

        request.Progress(new RunProgress.VerdictsRechecked(rechecks.Length, changed.Count));
        return executed.Overlaid(new OrchestrationResult(changed, second.Timings, second.WorkerRestarts, new Dictionary<MutantId, DetectionRow>()))
            with { Detections = executed.Detections };
    }

    /// <summary>全名簿を逆の順に並べた新規 process での実行形。揺れは全名簿で見るので、一部のテストを先に試さない</summary>
    private static MutantExecution.Isolated Reversed(MutantExecution.Isolated isolated) =>
        new([.. isolated.TestOrder.Reverse()], isolated.BudgetMs);

    /// <summary>実行で確定した判定の、検出か未検出か。それ以外なら不在</summary>
    private static bool? Settled(MutantVerdict? verdict) =>
        verdict switch
        {
            MutantVerdict.Killed or MutantVerdict.TimedOut => true,
            MutantVerdict.Survived => false,
            _ => null,
        };

    /// <summary>二回の判定の照合。揺れたか確かめられなければ未判定、一致すれば不在</summary>
    private static MutantVerdict.Unjudged? Compared(MutantVerdict first, MutantVerdict? second) =>
        (Settled(first), Settled(second)) switch
        {
            (_, null) => new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure($"the recheck of the {VerdictNames.For(first)} verdict did not settle")),
            var (before, after) when before == after => null,
            _ => new MutantVerdict.Unjudged(new UnjudgedCause.Unstable(VerdictNames.For(first), VerdictNames.For(second!))),
        };
}
