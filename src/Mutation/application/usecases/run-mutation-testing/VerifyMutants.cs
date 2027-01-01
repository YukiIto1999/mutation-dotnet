using Mutation.Domain;

namespace Mutation.Application;

/// <summary>一括で織り込んだ変異の計画の実行と求められた再検証と判定し直し</summary>
/// <param name="workerRuns">worker 実行の port</param>
internal sealed partial class VerifyMutants(IWorkerRuns workerRuns)
{
    /// <summary>計画した変異の判定の確定と確定ごとの追記</summary>
    /// <remarks>
    /// 判定し直しを求められた走行では一回目の検出と未検出はまだ確定していないので追記の対象外
    /// 止まった走行の記録に一回目の検出と未検出を残すと確かめていない判定を次の走行が継承
    /// </remarks>
    /// <param name="request">実行する計画とその実行に要る入力一式</param>
    /// <returns>計画した全変異の判定と実行の記録</returns>
    public async Task<OrchestrationResult> ExecuteAsync(VerificationRequest request)
    {
        if (!request.Execution.Recheck)
        {
            return await RunAsync(request).ConfigureAwait(false);
        }

        void Record(MutantId id, MutantVerdict verdict)
        {
            if (Settled(verdict) is null)
            {
                request.Record(id, verdict);
            }
        }

        return await RecheckAsync(
                request,
                await RunAsync(request with { Record = Record }).ConfigureAwait(false)
            )
            .ConfigureAwait(false);
    }

    /// <summary>計画の実行と求められた場合の生存の再検証</summary>
    private async Task<OrchestrationResult> RunAsync(VerificationRequest request)
    {
        var toValidate = request.Execution.ValidateSurvivors
            ? request.Plans.Where(NeedsSurvivorValidation).Select(plan => plan.MutantId).ToHashSet()
            : null;

        void Record(MutantId id, MutantVerdict verdict)
        {
            if (verdict is not MutantVerdict.Survived || toValidate?.Contains(id) != true)
            {
                request.Record(id, verdict);
            }
        }

        var executed = await workerRuns
            .ExecuteAsync(
                request.Launch,
                request.Baseline,
                request.Plans,
                WorkerLimit(request),
                request.Execution.DetectionMatrix,
                request.Progress,
                new ExecutionControl(Record, request.Cancellation)
            )
            .ConfigureAwait(false);
        return toValidate is { Count: > 0 }
            ? await RevalidateSurvivorsAsync(request, executed).ConfigureAwait(false)
            : executed;
    }

    /// <summary>
    /// 同時実行数の上限
    /// 生存の再確認は重ねずに実行
    /// strict では利用者が上限を上げない限り同じファイルやサービスを使う可能性のある変異の検査を重ねずに実行
    /// テストランナー自身の並列設定は変更の対象外
    /// </summary>
    private static int WorkerLimit(VerificationRequest request, bool confirmingSurvival = false) =>
        (confirmingSurvival, request.Execution.Mode) switch
        {
            (true, _) => 1,
            (_, VerificationMode.Strict) => request.Execution.StrictConcurrency,
            _ => request.Execution.Concurrency,
        };

    /// <summary>生存の再検証を要する共有 worker の計画</summary>
    private static bool NeedsSurvivorValidation(MutantPlan plan) =>
        plan.Execution is not MutantExecution.Isolated;

    /// <summary>被覆外のテストによる間接的な検出を含む生存の再検証</summary>
    /// <remarks>新規 process で結果を確定できなければ元の生存は不採用</remarks>
    private async Task<OrchestrationResult> RevalidateSurvivorsAsync(
        VerificationRequest request,
        OrchestrationResult executed
    )
    {
        var survivedPlans = request
            .Plans.Where(p =>
                NeedsSurvivorValidation(p)
                && executed.Verdicts.GetValueOrDefault(p.MutantId) is MutantVerdict.Survived
            )
            .ToArray();
        if (survivedPlans.Length == 0)
        {
            return executed;
        }

        var suite = MutantScheduler.FullSuite(request.Baseline);
        for (var i = 0; i < survivedPlans.Length; i++)
        {
            survivedPlans[i] = survivedPlans[i] with { Execution = suite };
        }

        var revalidated = await workerRuns
            .ExecuteAsync(
                request.Launch,
                request.Baseline,
                survivedPlans,
                WorkerLimit(request, confirmingSurvival: true),
                request.Execution.DetectionMatrix,
                request.Progress,
                new ExecutionControl(request.Record, request.Cancellation)
            )
            .ConfigureAwait(false);
        return executed.Overlaid(revalidated);
    }
}

/// <summary>計画の実行に要る入力一式</summary>
/// <param name="Plans">実行する変異の計画</param>
/// <param name="Baseline">基準実行の観測</param>
/// <param name="Launch">worker の起動情報</param>
/// <param name="Execution">実行と判定の制御</param>
/// <param name="Record">確定した判定の追記先</param>
/// <param name="Progress">進行を伝える通知先</param>
/// <param name="Cancellation">取り消しの要求</param>
internal sealed record VerificationRequest(
    IReadOnlyList<MutantPlan> Plans,
    BaselineProfile Baseline,
    WorkerLaunchPlan Launch,
    ExecutionSettings Execution,
    Action<MutantId, MutantVerdict> Record,
    Action<RunProgress> Progress,
    CancellationToken Cancellation
);
