using Mutation.Domain;

namespace Mutation.Application;

internal sealed partial class VerifyMutants
{
    /// <summary>実行で判定した変異について全名簿を逆の順に並べた新規 process での判定し直しと揺れた判定の未判定への置き換え</summary>
    /// <remarks>
    /// 検出 (Killed・Timeout) と未検出 (Survived) が二回の判定で食い違えば変異の下でテストの結果が揺れたとみなして未判定
    /// 判定し直しが runner の失敗などで確定しないか走行が止まって判定し直していなければ揺れの有無を確かめられないので未判定
    /// </remarks>
    /// <param name="request">実行した計画とその実行に要る入力一式</param>
    /// <param name="executed">一回目の実行の判定</param>
    /// <returns>確かめられなかった判定を未判定に置き換えた判定</returns>
    private async Task<OrchestrationResult> RecheckAsync(
        VerificationRequest request,
        OrchestrationResult executed
    )
    {
        var rechecks = request
            .Plans.Where(plan =>
                Settled(executed.Verdicts.GetValueOrDefault(plan.MutantId)) is not null
            )
            .Select(plan => plan with { Execution = Reversed(plan.Execution.ToIsolated()) })
            .ToArray();
        if (rechecks.Length == 0)
        {
            return executed;
        }

        var second = request.Cancellation.IsCancellationRequested
            ? OrchestrationResult.None
            : await workerRuns
                .ExecuteAsync(
                    request.Launch,
                    request.Baseline,
                    rechecks,
                    WorkerLimit(request),
                    detectionMatrix: false,
                    _ => { },
                    new ExecutionControl(
                        (id, verdict) =>
                            request.Record(id, Concluded(executed.Verdicts[id], verdict)),
                        request.Cancellation
                    )
                )
                .ConfigureAwait(false);
        var notRun = new MutantVerdict.Unjudged(new UnjudgedCause.NotRun());
        var concluded = rechecks
            .Select(plan => plan.MutantId)
            .ToDictionary(
                id => id,
                id =>
                    Concluded(
                        executed.Verdicts[id],
                        second.Verdicts.GetValueOrDefault(id) ?? notRun
                    )
            );
        if (concluded.Values.Count(verdict => !IsUnreached(verdict)) is > 0 and var rechecked)
        {
            request.Progress(
                new RunProgress.VerdictsRechecked(
                    rechecked,
                    concluded.Values.Count(verdict =>
                        verdict is MutantVerdict.Unjudged && !IsUnreached(verdict)
                    )
                )
            );
        }

        return executed.Overlaid(second with { Verdicts = concluded }) with
        {
            Detections = executed.Detections,
        };
    }

    /// <summary>
    /// 全名簿を逆の順に並べた新規 process での実行形
    /// 揺れは全名簿で見るので一部のテストを先に試さない実行形
    /// </summary>
    private static MutantExecution.Isolated Reversed(MutantExecution.Isolated isolated) =>
        new([.. isolated.TestOrder.Reverse()], isolated.BudgetMs);

    /// <summary>実行で確定した判定が検出か未検出かを示す値(それ以外なら不在)</summary>
    private static bool? Settled(MutantVerdict? verdict) =>
        verdict switch
        {
            MutantVerdict.Killed or MutantVerdict.TimedOut => true,
            MutantVerdict.Survived => false,
            _ => null,
        };

    /// <summary>走行が止まったために実行に至らなかったか途中で止めた判定かどうかを示す値</summary>
    private static bool IsUnreached(MutantVerdict verdict) =>
        verdict
            is MutantVerdict.Unjudged { Cause: UnjudgedCause.NotRun or UnjudgedCause.Interrupted };

    /// <summary>
    /// 二回の判定に基づく変異一件の判定
    /// 一致すれば一回目の判定
    /// 判定が揺れた場合か確かめられない場合は未判定
    /// </summary>
    private static MutantVerdict Concluded(MutantVerdict first, MutantVerdict second)
    {
        if (IsUnreached(second))
        {
            return second;
        }

        if (Settled(second) is not { } detected)
        {
            return new MutantVerdict.Unjudged(
                new UnjudgedCause.RunnerFailure(
                    $"the recheck of the {VerdictNames.For(first)} verdict did not settle"
                )
            );
        }

        return detected == Settled(first)
            ? first
            : new MutantVerdict.Unjudged(
                new UnjudgedCause.Unstable(VerdictNames.For(first), VerdictNames.For(second))
            );
    }
}
