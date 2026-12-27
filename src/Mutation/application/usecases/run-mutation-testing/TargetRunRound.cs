using Mutation.Domain;

namespace Mutation.Application;

internal sealed partial class TargetRun
{
    /// <summary>選んだ変異の、織り込んだ assembly での実行と単体の source での検査</summary>
    /// <remarks>
    /// 織り込んだ assembly の実行は配備済みの file だけを読むので、走行の間に source を編集しても結果は変わらない。
    /// 単体の source での検査は build の入力も読み直すので、全ての入力の内容が置き換わっていないことを前提にする
    /// </remarks>
    /// <param name="judging">判定に要る入力一式</param>
    /// <param name="schedule">織り込んだ変異の実行計画</param>
    /// <param name="state">これまでの判定を持つ対象結果</param>
    /// <param name="wanted">この回で判定する変異か</param>
    /// <param name="record">確定した判定の追記先</param>
    /// <returns>この回の判定を足した対象結果</returns>
    private async Task<TargetResult> RoundAsync(
        Judging judging,
        SchedulingOutcome schedule,
        TargetResult state,
        Func<MutantId, bool> wanted,
        Action<MutantId, MutantVerdict> record
    )
    {
        var session = judging.Session;
        MutantPlan[] plans = [.. schedule.Plans.Where(plan => wanted(plan.MutantId))];
        if (plans.Length > 0)
        {
            await using var gate = new InputGate(
                judging.Target.Inputs,
                InputScope.Deployed,
                record,
                session.Cancellation
            );
            var before = new OrchestrationResult(
                state.Verdicts,
                state.MutantTimings,
                state.WorkerRestarts,
                state.Detections
            );
            var after = before.Overlaid(
                await verify
                    .ExecuteAsync(
                        new VerificationRequest(
                            plans,
                            judging.Baseline,
                            judging.Launch!,
                            session.Request.Execution,
                            gate.Record,
                            session.Progress,
                            gate.Cancellation
                        )
                    )
                    .ConfigureAwait(false)
            );
            state = gate.Settle(
                state with
                {
                    Verdicts = after.Verdicts,
                    MutantTimings = after.Timings,
                    WorkerRestarts = after.WorkerRestarts,
                    Detections = after.Detections,
                },
                plans.Select(plan => plan.MutantId)
            );
        }

        Mutant[] candidates = [.. judging.Replayed.Where(mutant => wanted(mutant.Id))];
        return candidates.Length == 0
            ? state
            : await ReplayAsync(judging, state, candidates, record).ConfigureAwait(false);
    }

    /// <summary>選んだ変異の、単体の source での検査</summary>
    /// <param name="judging">判定に要る入力一式</param>
    /// <param name="state">これまでの判定を持つ対象結果</param>
    /// <param name="candidates">この回で判定する一件以上の変異</param>
    /// <param name="record">確定した判定の追記先</param>
    /// <returns>候補の判定を足した対象結果</returns>
    private async Task<TargetResult> ReplayAsync(
        Judging judging,
        TargetResult state,
        Mutant[] candidates,
        Action<MutantId, MutantVerdict> record
    )
    {
        var session = judging.Session;
        await using var gate = new InputGate(
            judging.Target.Inputs,
            InputScope.Everything,
            record,
            session.Cancellation
        );
        var judged = state;
        try
        {
            judged = await SourceFallback
                .CompleteAsync(
                    reference,
                    workerRuns,
                    session with
                    {
                        Cancellation = gate.Cancellation,
                    },
                    judging.Target,
                    state,
                    candidates,
                    judging.Baseline,
                    gate.Record
                )
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (gate.Explains(exception))
        {
            // 読めなくなった入力の失敗は、確定していなかった変異の未判定の理由として残す
        }

        return gate.Settle(judged, candidates.Select(mutant => mutant.Id));
    }
}
