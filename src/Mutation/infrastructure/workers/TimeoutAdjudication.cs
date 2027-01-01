using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>実行時間の期限か常駐メモリの上限を超えた変異について変異による超過かの確かめ</summary>
/// <remarks>
/// 期限は基準実行の所要時間から決めた固定の値なので機が基準より遅ければ無限走行でない変異も期限を超過
/// 常駐メモリの上限も基準実行の最大から決めた値
/// 共有した worker が先の変異の残りを抱えていれば際限なく確保しない変異も上限を超過
/// 超えた変異ごとに変異のない対照の所要時間と常駐メモリの最大を今の機で測定
/// 対照の測定から作り直した資源で変異をもう一度走らせてまた超えたときだけ timeout の検出
/// 対照の実行が worker を開けないか失敗を返したときは遅れの測定が成立しないので競合とせず runner の失敗の未判定
/// 対照を先に走らせるのは資源が今の機に合わないまま変異を再実行して期限を二度使わないため
/// </remarks>
/// <param name="isolationRuns">隔離 process での実行係</param>
/// <param name="roster">連番順のテストの名簿</param>
/// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
internal sealed class TimeoutAdjudication(
    IsolationRuns isolationRuns,
    TestRoster roster,
    bool detectionMatrix
)
{
    /// <summary>上限を超えた変異の確かめ</summary>
    /// <param name="plan">
    /// 上限を超えた変異計画
    /// その変異計画の隔離側のテスト列と予算での確かめ
    /// </param>
    /// <param name="cancellation">取り消しの要求(受けたら結果は採られない扱い)</param>
    /// <returns>
    /// 対照が終わらなければ競合の未判定
    /// 対照が失敗したなら runner の失敗の未判定
    /// 再実行が終われば再実行の判定
    /// また超えたなら検出に数える timeout
    /// </returns>
    public async Task<IsolationOutcome> AdjudicateAsync(
        MutantPlan plan,
        CancellationToken cancellation
    )
    {
        var (order, budgetMs) = plan.Execution.IsolatedSlice;
        var limitMs = TimeoutJudgement.ControlCeiling(budgetMs);
        var control = await isolationRuns
            .ControlAsync(order, limitMs, cancellation)
            .ConfigureAwait(false);
        if (control.CompletedMs is not { } controlMs)
        {
            UnjudgedCause cause =
                control.Failure ?? (UnjudgedCause)new UnjudgedCause.ContendedTimeout(limitMs);
            return new IsolationOutcome(
                new MutantVerdict.Unjudged(cause),
                0,
                control.ElapsedMs,
                detectionMatrix ? DetectionRows.From(order, roster, null) : null
            );
        }

        var allowance = isolationRuns.Remeasured(budgetMs, controlMs, control.PeakBytes);
        return await isolationRuns.RerunAsync(plan, allowance, cancellation).ConfigureAwait(false);
    }
}
