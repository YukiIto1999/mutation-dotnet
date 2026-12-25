using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>実行時間の期限を超えた変異の、検出か競合による遅れかの確かめ</summary>
/// <remarks>
/// 期限は基準実行の所要時間から決めた固定の値なので、機が基準より遅ければ、無限走行でない変異も超える
/// 超えた変異ごとに、変異のない対照の所要時間を今の機で測り、それから作り直した予算で変異をもう一度走らせ、また超えたときだけ timeout の検出とする
/// 対照の実行が worker を開けないか失敗を返したときは、遅れの測定が成立しないので、競合とせず runner の失敗の未判定にする
/// 対照を先に走らせるのは、予算が今の機に合わないまま変異を再実行して期限を二度使わないため
/// </remarks>
/// <param name="isolationRuns">隔離 process での実行係</param>
/// <param name="roster">連番順のテストの名簿</param>
/// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
internal sealed class TimeoutAdjudication(IsolationRuns isolationRuns, TestRoster roster, bool detectionMatrix)
{
    /// <summary>期限を超えた変異の確かめ</summary>
    /// <param name="plan">期限を超えた変異計画。その隔離側のテスト列と予算で確かめる</param>
    /// <param name="cancellation">取り消しの要求。受けたら結果は採られない</param>
    /// <returns>対照が終わらなければ競合の未判定、対照が失敗したなら runner の失敗の未判定、再実行が終われば再実行の判定、また超えたなら検出に数える timeout</returns>
    public async Task<IsolationOutcome> AdjudicateAsync(MutantPlan plan, CancellationToken cancellation)
    {
        var (order, budgetMs) = plan.Execution.IsolatedSlice;
        var limitMs = TimeoutJudgement.ControlCeiling(budgetMs);
        var control = await isolationRuns.ControlAsync(order, limitMs, cancellation).ConfigureAwait(false);
        if (control.CompletedMs is not { } controlMs)
        {
            UnjudgedCause cause = control.Failure ?? (UnjudgedCause)new UnjudgedCause.ContendedTimeout(limitMs);
            return new IsolationOutcome(new MutantVerdict.Unjudged(cause), 0, control.ElapsedMs, detectionMatrix ? DetectionRows.From(order, roster, null) : null);
        }

        var remeasured = plan with { Execution = plan.Execution.ToIsolated() with { BudgetMs = TimeoutJudgement.Rebudget(budgetMs, controlMs) } };
        return await isolationRuns.RunAsync(remeasured, cancellation).ConfigureAwait(false);
    }
}
