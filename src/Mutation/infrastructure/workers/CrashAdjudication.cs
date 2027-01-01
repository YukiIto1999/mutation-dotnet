using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>変異の下で worker が run の応答を返さず終了したときの変異による検出かどうかの確かめ</summary>
/// <remarks>
/// 無限再帰による stack overflow のように変異が test host の process ごと落とすと失敗したテストの識別子が返らない状況
/// まず変異のない同じテスト列を新規 process で走らせて全テストが成功しなければ環境の失敗として runner の失敗の未判定
/// 変異のないテスト列の実行が終わらなければ競合の未判定
/// 変異のない実行が成功すれば変異の下でテスト列を半分ずつ新規 process で走らせて異常終了する側へ絞り込み
/// 一件まで絞れたらそのテストの検出
/// 部分の実行が失敗したテストを識別子で示せばその検出を採用
/// 対照から作り直した上限を超えれば timeout の検出
/// 両半分のどちらも異常終了しなければテストの組み合わせや実行ごとに変わる原因なので runner の失敗の未判定
/// 最初から一件のテスト列はもう一度走らせて異常終了が再現したときだけ検出
/// </remarks>
/// <param name="isolationRuns">隔離 process での実行係</param>
/// <param name="roster">連番順のテストの名簿</param>
/// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
internal sealed class CrashAdjudication(
    IsolationRuns isolationRuns,
    TestRoster roster,
    bool detectionMatrix
)
{
    /// <summary>異常終了した変異の確かめ</summary>
    /// <param name="plan">
    /// 隔離 process で異常終了した変異計画
    /// その隔離側のテスト列と予算での確かめ
    /// </param>
    /// <param name="cancellation">取り消しの要求(受けたら結果は不採用)</param>
    /// <returns>
    /// 異常終了を一件のテストに帰せたならそのテストの検出
    /// 部分の実行の検出か timeout ならその判定
    /// それ以外は runner の失敗の未判定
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
        var tally = new Tally(control.ElapsedMs);
        if (control.CompletedMs is not { } controlMs)
        {
            return tally.Unjudged(
                control.Failure ?? (UnjudgedCause)new UnjudgedCause.ContendedTimeout(limitMs),
                Unobserved(order)
            );
        }

        var allowance = isolationRuns.Remeasured(budgetMs, controlMs, control.PeakBytes);

        IReadOnlyList<TestIndex> suspects = order;
        while (suspects.Count > 1)
        {
            var (settled, crashing) = await HalveAsync(
                    plan,
                    suspects,
                    allowance,
                    tally,
                    cancellation
                )
                .ConfigureAwait(false);
            if (settled is not null)
            {
                return settled;
            }

            if (crashing is null)
            {
                return tally.Unjudged(
                    new UnjudgedCause.RunnerFailure(
                        "the worker exited without a test result under the mutant, but neither half of the tests reproduced the exit"
                    ),
                    Unobserved(order)
                );
            }

            suspects = crashing;
        }

        // 一件のテスト列は絞り込みで再現を確かめていないのでもう一度走行
        if (
            suspects.Count == order.Count
            && await ReproduceAsync(plan, suspects, allowance, tally, cancellation)
                .ConfigureAwait(false)
                is { } unreproduced
        )
        {
            return unreproduced;
        }

        var witness = roster.Id(suspects[0]);
        return tally.Judged(new MutantVerdict.Killed(witness), Row(order, witness));
    }

    /// <summary>最初から一件のテスト列を変異の下でもう一度走らせて異常終了が再現しなければ確かめを終える結果</summary>
    /// <param name="plan">異常終了した変異計画</param>
    /// <param name="suspects">隔離側のテスト列そのものである一件のテスト列</param>
    /// <param name="allowance">部分の実行に許す資源(対照の実測から決定)</param>
    /// <param name="tally">所要時間と実行テスト数の合計先</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>
    /// 再実行が確かめを終えればその確定結果
    /// 異常終了が再現しなければ runner の失敗の未判定
    /// 異常終了が再現すれば不在
    /// </returns>
    private async Task<IsolationOutcome?> ReproduceAsync(
        MutantPlan plan,
        IReadOnlyList<TestIndex> suspects,
        RunAllowance allowance,
        Tally tally,
        CancellationToken cancellation
    )
    {
        var order = plan.Execution.IsolatedSlice.TestOrder;
        var rerun = tally.Add(
            await isolationRuns
                .RunSubsetAsync(plan, suspects, allowance, cancellation)
                .ConfigureAwait(false)
        );
        if (Settled(rerun, order, tally, cancellation) is { } settled)
        {
            return settled;
        }

        return rerun.WorkerCrashed
            ? null
            : tally.Unjudged(
                new UnjudgedCause.RunnerFailure(
                    "the worker exited without a test result under the mutant, but the exit did not reproduce"
                ),
                Unobserved(order)
            );
    }

    /// <summary>疑わしいテスト列の前半と後半を変異の下で順に新規 process で走らせる処理</summary>
    /// <param name="plan">異常終了した変異計画</param>
    /// <param name="suspects">異常終了を引き起こすテストを含む二件以上のテスト列</param>
    /// <param name="allowance">部分の実行に許す資源(対照の実測から決定)</param>
    /// <param name="tally">所要時間と実行テスト数の合計先</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>
    /// 確かめを終える結果があればその確定結果(無ければ異常終了した側)
    /// どちらの半分も異常終了しなければ両方とも不在
    /// </returns>
    private async Task<(IsolationOutcome? Settled, IReadOnlyList<TestIndex>? Crashing)> HalveAsync(
        MutantPlan plan,
        IReadOnlyList<TestIndex> suspects,
        RunAllowance allowance,
        Tally tally,
        CancellationToken cancellation
    )
    {
        var order = plan.Execution.IsolatedSlice.TestOrder;
        var half = suspects.Count / 2;
        foreach (var part in new[] { suspects.Take(half).ToArray(), suspects.Skip(half).ToArray() })
        {
            var probe = tally.Add(
                await isolationRuns
                    .RunSubsetAsync(plan, part, allowance, cancellation)
                    .ConfigureAwait(false)
            );
            if (Settled(probe, order, tally, cancellation) is { } settled)
            {
                return (settled, null);
            }

            if (probe.WorkerCrashed)
            {
                return (null, part);
            }
        }

        return (null, null);
    }

    /// <summary>部分の実行一件が確かめを終える場合の確定結果</summary>
    /// <param name="probe">部分の実行の結果</param>
    /// <param name="order">隔離側のテスト列</param>
    /// <param name="tally">所要時間と実行テスト数の合計</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>
    /// 取り消しを受けていれば中断の未判定
    /// テストの失敗を示していればその検出
    /// 全テストの対照から作り直した上限を超えていれば timeout
    /// それ以外は不在
    /// </returns>
    private IsolationOutcome? Settled(
        IsolationOutcome probe,
        IReadOnlyList<TestIndex> order,
        Tally tally,
        CancellationToken cancellation
    ) =>
        (cancellation.IsCancellationRequested, probe.Verdict) switch
        {
            (true, _) => tally.Unjudged(new UnjudgedCause.Interrupted(), Unobserved(order)),
            (false, MutantVerdict.Killed killed) => tally.Judged(
                killed,
                Row(order, killed.KillerTest)
            ),
            (false, MutantVerdict.TimedOut exceeded) => tally.Judged(exceeded, Unobserved(order)),
            _ => null,
        };

    /// <summary>
    /// 検出を一件のテストに帰した行
    /// そのテストだけが失敗し他のテストの結果は未観測
    /// </summary>
    private DetectionRow? Row(IReadOnlyList<TestIndex> order, string witness) =>
        detectionMatrix
            ? new DetectionRow(
                order,
                order.Where(test => roster.Id(test) == witness).ToArray(),
                order.Where(test => roster.Id(test) != witness).ToArray()
            )
            : null;

    /// <summary>判定できなかった変異について全テストを未実行とする行</summary>
    private DetectionRow? Unobserved(IReadOnlyList<TestIndex> order) =>
        detectionMatrix ? DetectionRows.From(order, roster, null) : null;

    /// <summary>確かめに使った実行の所要時間と実行テスト数の合計</summary>
    /// <param name="controlMs">変異のない対照の実行の所要時間</param>
    private sealed class Tally(double controlMs)
    {
        /// <summary>対照と部分の実行の所要時間の合計</summary>
        private double elapsedMs = controlMs;

        /// <summary>部分の実行が始めたテスト数の合計</summary>
        private int executed;

        /// <summary>部分の実行一件の合算</summary>
        /// <param name="probe">部分の実行の結果</param>
        /// <returns>合算した実行の結果そのもの</returns>
        public IsolationOutcome Add(IsolationOutcome probe)
        {
            elapsedMs += probe.ElapsedMs;
            executed += probe.ExecutedTests;
            return probe;
        }

        /// <summary>検出の確定結果と合計の記録</summary>
        public IsolationOutcome Judged(MutantVerdict detected, DetectionRow? row) =>
            new(detected, executed, elapsedMs, row);

        /// <summary>未判定の確定結果と合計の記録</summary>
        public IsolationOutcome Unjudged(UnjudgedCause cause, DetectionRow? row) =>
            new(new MutantVerdict.Unjudged(cause), executed, elapsedMs, row);
    }
}
