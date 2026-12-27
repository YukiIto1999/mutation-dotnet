using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>環境変数で事前活性化した新規 process での変異一件の検査</summary>
/// <remarks>
/// 新規 process には probe 上限を課さない。上限は共有 host で無限走行を早く打ち切るための推定で、新規 process では期限と対照の実行が時間切れを決める
/// 判定は要求したテストの識別子の観測で裏付ける。裏付けの規則は RunEvidence が持つ。検出行列を求めない run は最初の失敗で打ち切る。対照の run は全テストの結果を求める
/// 常駐メモリの上限は起動情報のものを課し、対照の run には課さない。対照の実測から、同じ変異の再実行の上限を決め直す
/// 同時に走る隔離 process は lane ごとに一つと、先に起動した一つまで。テスト実行体が内部で並列に走っても lane 数より絞らない。重ねると一本ずつは遅くなるが、全体は早く終わる
/// </remarks>
/// <param name="launch">worker の起動情報</param>
/// <param name="roster">連番順のテストの名簿</param>
/// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
/// <param name="deadlines">run 応答を待つ上限の決め方</param>
/// <param name="lanes">隔離の計画を同時に消化する lane の数</param>
/// <param name="admission">実測したメモリによる起動の待たせ。この実行係が破棄する</param>
public sealed partial class IsolationRuns(
    WorkerLaunchPlan launch,
    TestRoster roster,
    bool detectionMatrix,
    RunDeadlines deadlines,
    int lanes,
    MemoryAdmission admission
) : IDisposable
{
    /// <summary>どの変異にも当たらない連番。活性化する変異のない対照の run が指す</summary>
    private const int NoMutant = -1;

    /// <summary>隔離実行の同時本数の絞り。lane ごとの実行と、先に起動する一つの枠</summary>
    private readonly SemaphoreSlim gate = new(lanes + 1, lanes + 1);

    /// <summary>一計画の隔離実行。同時実行は絞られる形</summary>
    /// <remarks>取り消しを受けたら、待っていた実行には取りかからず、実行中の process は止める。その結果は採らない</remarks>
    /// <param name="plan">実行する変異計画</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <param name="next">この実行の間に worker を起動しておく次の計画。無ければ不在</param>
    /// <returns>確定結果と実行の記録</returns>
    public Task<IsolationOutcome> RunAsync(
        MutantPlan plan,
        CancellationToken cancellation,
        MutantPlan? next = null
    ) =>
        RunAsync(
            plan,
            new RunAllowance(plan.Execution.IsolatedSlice.BudgetMs, launch.MemoryLimitBytes),
            next,
            cancellation
        );

    /// <summary>上限を超えた変異の、対照の実測から決め直した資源での再実行</summary>
    /// <param name="plan">上限を超えた変異計画</param>
    /// <param name="allowance">対照から決め直した資源</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>確定結果と実行の記録</returns>
    public Task<IsolationOutcome> RerunAsync(
        MutantPlan plan,
        RunAllowance allowance,
        CancellationToken cancellation
    ) =>
        RunAsync(
            plan with
            {
                Execution = plan.Execution.ToIsolated(),
            },
            allowance,
            null,
            cancellation
        );

    /// <summary>今の機で測った対照からの、同じテスト列か、その一部を変異の下で走らせる資源。最初の実行より少なくしない</summary>
    /// <param name="budgetMs">最初の実行の実行時間予算</param>
    /// <param name="controlMs">対照の run の所要時間</param>
    /// <param name="controlPeakBytes">対照の worker の常駐メモリの最大。測れなければ不在</param>
    /// <returns>再実行に許す資源</returns>
    public RunAllowance Remeasured(double budgetMs, double controlMs, long? controlPeakBytes) =>
        new RunAllowance(budgetMs, launch.MemoryLimitBytes).Remeasured(controlMs, controlPeakBytes);

    /// <summary>指定した資源での一計画の隔離実行</summary>
    private async Task<IsolationOutcome> RunAsync(
        MutantPlan plan,
        RunAllowance allowance,
        MutantPlan? next,
        CancellationToken cancellation
    )
    {
        var order = plan.Execution.IsolatedSlice.TestOrder;
        var request = Request(plan.MutantId.Value, order, detectionMatrix) with
        {
            Partial = plan.Execution is MutantExecution.Isolated { Partial: true },
        };
        var attempt = await AttemptAsync(request, allowance, next, cancellation)
            .ConfigureAwait(false);
        return attempt is null
            ? new IsolationOutcome(
                new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()),
                0,
                0,
                Row(order, null)
            )
            : Outcome(plan, attempt, order, request.TestIds);
    }

    /// <summary>変異を活性化した新規 process で、隔離側のテスト列の一部だけを走らせる実行。最初の失敗で打ち切る</summary>
    /// <remarks>worker の異常終了を引き起こすテストへ絞るための実行で、検出行列の行は残さない</remarks>
    /// <param name="plan">変異計画</param>
    /// <param name="tests">走らせる、隔離側のテスト列の一部</param>
    /// <param name="allowance">許す資源</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>部分のテスト列での確定結果と、worker が応答せず終了したかの記録</returns>
    public async Task<IsolationOutcome> RunSubsetAsync(
        MutantPlan plan,
        IReadOnlyList<TestIndex> tests,
        RunAllowance allowance,
        CancellationToken cancellation
    )
    {
        var request = Request(plan.MutantId.Value, tests, allFailures: false);
        var attempt = await AttemptAsync(request, allowance, null, cancellation)
            .ConfigureAwait(false);
        if (attempt is null)
        {
            return new IsolationOutcome(
                new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()),
                0,
                0,
                null
            );
        }

        if (attempt.InitFailure is { } initFailure)
        {
            return new IsolationOutcome(
                new MutantVerdict.Unjudged(initFailure),
                0,
                attempt.TotalMs,
                null
            );
        }

        var verdict = RunEvidence.Judge(
            attempt.Exchange,
            attempt.WorkerExited,
            new RunExpectation(request.TestIds, false, false)
        );
        return new IsolationOutcome(
            verdict,
            Executed(attempt.Exchange),
            attempt.TotalMs,
            null,
            attempt.Exchange.Overrun,
            Crashed(attempt)
        );
    }

    /// <summary>変異のない同じテスト列を新規 process で走らせる対照の実行。今の機での所要時間と常駐メモリの最大を測る</summary>
    /// <remarks>
    /// 変異のない実行は際限なく確保しないので、常駐メモリの上限を課さずに実際の最大を測る
    /// 途中で打ち切らず全テストを走らせ、所要時間を実行全体の長さにする
    /// 要求した全テストがちょうど一度ずつ成功したときだけ所要時間を採る。失敗や欠落のある対照は遅れの測定にならないので runner の失敗にする
    /// </remarks>
    /// <param name="order">対照にする変異計画の、隔離側のテスト列</param>
    /// <param name="limitMs">終わるのを待つ長さ</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>実行の所要時間。待つ間に終わらなければ不在</returns>
    public async Task<ControlRun> ControlAsync(
        IReadOnlyList<TestIndex> order,
        double limitMs,
        CancellationToken cancellation
    )
    {
        var request = Request(NoMutant, order, allFailures: true);
        var attempt = await AttemptAsync(
                request,
                new RunAllowance(limitMs, null),
                null,
                cancellation
            )
            .ConfigureAwait(false);
        var failure = ControlFailure(attempt, request.TestIds);
        var passed =
            failure is null
            && attempt?.Exchange is { Overrun: null, Response: WorkerResponse.RunCompleted };
        return new ControlRun(
            passed ? attempt!.RunMs : null,
            attempt?.TotalMs ?? 0,
            failure,
            attempt?.PeakBytes
        );
    }

    /// <inheritdoc />
    public void Dispose()
    {
        AbandonStaged();
        gate.Dispose();
        admission.Dispose();
    }

    /// <summary>全件を要求したときは変異をロードした後の追加のテストも見逃さない指示の構築</summary>
    private WorkerRequest.Run Request(
        int mutantId,
        IReadOnlyList<TestIndex> order,
        bool allFailures
    ) =>
        new(mutantId, order.Select(roster.Id).ToArray(), AllFailures: allFailures)
        {
            RequireFullRoster = order.Count == roster.Ids.Count,
        };

    /// <summary>検出行列を求める実行での run の応答からの行</summary>
    private DetectionRow? Row(IReadOnlyList<TestIndex> order, WorkerResponse? response) =>
        detectionMatrix ? DetectionRows.From(order, roster, response) : null;
}
