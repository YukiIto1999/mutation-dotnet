using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>実行時間の期限を超えた変異の、検出か競合による遅れかの確かめ</summary>
/// <remarks>
/// 期限は基準実行の所要時間から決めた固定の値なので、機が基準より遅ければ、無限走行でない変異も超える
/// 超えた変異ごとに、変異のない対照の実行が予算に収まるかを測る。収まらなければ TimeoutJudgement の待ちを置いて測り直し、待ちが尽きても収まらなければ未判定にする
/// 対照の実行が worker を開けないか失敗を返したときは、遅れの測定が成立しないので、競合とせず runner の失敗の未判定にする
/// 収まれば新規 process でもう一度実行し、また超えたときだけ timeout の検出とする
/// 対照を先に走らせるのは、競合が続く間は再実行も同じく超えるので、再実行に期限を二度使わないため
/// </remarks>
/// <param name="isolationRuns">隔離 process での実行係</param>
/// <param name="roster">連番順のテストの名簿</param>
/// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
/// <param name="timing">測り直す前の待ちの境界</param>
internal sealed class TimeoutAdjudication(IsolationRuns isolationRuns, TestRoster roster, bool detectionMatrix, WorkerTiming timing)
{
    /// <summary>期限を超えた変異の確かめ</summary>
    /// <param name="plan">期限を超えた変異計画。その隔離側のテスト列と予算で確かめる</param>
    /// <param name="cancellation">取り消しの要求。受けたら結果は採られない</param>
    /// <returns>測り直しても競合が続いたなら未判定、対照が失敗したなら runner の失敗の未判定、再実行が終われば再実行の判定、また超えたなら検出に数える timeout</returns>
    public async Task<IsolationOutcome> AdjudicateAsync(MutantPlan plan, CancellationToken cancellation)
    {
        var (order, budgetMs) = plan.Execution.IsolatedSlice;
        var control = await isolationRuns.ControlAsync(plan, cancellation).ConfigureAwait(false);
        var spentMs = control.ElapsedMs;
        foreach (var wait in TimeoutJudgement.ContentionRetryWaits)
        {
            if (control.Failure is not null || TimeoutJudgement.Contention(control.CompletedMs, budgetMs) is null
                || !await timing.PauseAsync(wait, cancellation).ConfigureAwait(false))
            {
                break;
            }

            control = await isolationRuns.ControlAsync(plan, cancellation).ConfigureAwait(false);
            spentMs += control.ElapsedMs;
        }

        if (control.Failure is { } failure)
        {
            return Unjudged(failure, spentMs, order);
        }

        return TimeoutJudgement.Contention(control.CompletedMs, budgetMs) is { } contention
            ? Unjudged(contention, spentMs, order)
            : await isolationRuns.RunAsync(plan, cancellation).ConfigureAwait(false);
    }

    /// <summary>対照に費やした時間を持つ未判定の結果</summary>
    private IsolationOutcome Unjudged(UnjudgedCause cause, double spentMs, IReadOnlyList<TestIndex> order) =>
        new(new MutantVerdict.Unjudged(cause), 0, spentMs, detectionMatrix ? DetectionRows.From(order, roster, null) : null);
}
