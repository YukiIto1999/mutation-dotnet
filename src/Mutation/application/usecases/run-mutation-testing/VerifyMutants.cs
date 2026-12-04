using Mutation.Domain;

namespace Mutation.Application;

/// <summary>計画の算出、継承、実行、再検証、保存を貫く判定確定の workflow</summary>
/// <param name="workerRuns">worker 実行の port</param>
/// <param name="snapshots">保存と継承の port</param>
public sealed class VerifyMutants(IWorkerRuns workerRuns, ISnapshots snapshots)
{
    /// <summary>変異の判定の確定と確定ごとの追記</summary>
    /// <remarks>後続の検査がある場合は追記を残し最終保存は呼び出し側の責務</remarks>
    /// <param name="request">判定確定に要る入力一式</param>
    /// <returns>変異ごとの判定と実行の記録</returns>
    public async Task<OrchestrationResult> ExecuteAsync(VerificationRequest request)
    {
        var alive = request.Mutants.Where(m => !request.CompileErrorIds.Contains(m.Id)).ToArray();
        var schedule = MutantScheduler.Plan(alive, request.Baseline, request.Execution, PriorKillers(request, alive));
        request.Progress(
            new RunProgress.ExecutionPlanned(
                schedule.Plans.Count,
                schedule.NoCoverageMutants.Count,
                schedule.ExcludedStaticMutants.Count
            )
        );
        var inheriting = Inheriting(request);
        var inherited = inheriting ? Inherited(request) : new Dictionary<MutantId, MutantVerdict>();
        var plans = schedule.Plans.Where(p => !inherited.ContainsKey(p.MutantId)).ToArray();
        if (inheriting)
        {
            request.Progress(new RunProgress.VerdictsInherited(schedule.Plans.Count - plans.Length));
        }

        using var journal = snapshots.Begin(Checkpoint(request, schedule, inherited, plans));
        var toValidate = request.Execution.ValidateSurvivors
            ? plans.Where(NeedsSurvivorValidation).Select(plan => plan.MutantId).ToHashSet()
            : null;

        void Record(MutantId id, MutantVerdict verdict)
        {
            if (verdict is not MutantVerdict.Survived || toValidate?.Contains(id) != true)
            {
                journal.Append(id, verdict);
            }
        }

        var executed = await workerRuns
            .ExecuteAsync(
                request.Launch,
                request.Baseline,
                plans,
                WorkerLimit(request),
                request.Execution.DetectionMatrix,
                request.Progress,
                new ExecutionControl(Record, request.Cancellation)
            )
            .ConfigureAwait(false);
        if (toValidate is { Count: > 0 })
        {
            executed = await RevalidateSurvivorsAsync(request, plans, executed, journal).ConfigureAwait(false);
        }

        var verdicts = VerdictMerge.Merge(request.CompileErrorIds, schedule, inherited, executed.Verdicts);
        if (!request.DeferSnapshot)
        {
            journal.Commit(SaveRequest(request, verdicts));
        }

        return new OrchestrationResult(verdicts, executed.Timings, executed.WorkerRestarts, executed.Detections);
    }

    /// <summary>生存の再確認は重ねない。strict は利用者が上げない限り、同じファイルやサービスを使う可能性のある変異の検査を重ねない。テストランナー自身の並列設定には触れない</summary>
    private static int WorkerLimit(VerificationRequest request, bool confirmingSurvival = false) =>
        (confirmingSurvival, request.Execution.Mode) switch
        {
            (true, _) => 1,
            (_, VerificationMode.Strict) => request.Execution.StrictConcurrency,
            _ => request.Execution.Concurrency,
        };

    /// <summary>実行の前に分かっている判定を持つ保存の内容。これから実行する変異は未判定で置く</summary>
    private static SnapshotSaveRequest Checkpoint(
        VerificationRequest request,
        SchedulingOutcome schedule,
        IReadOnlyDictionary<MutantId, MutantVerdict> inherited,
        IReadOnlyList<MutantPlan> plans
    ) =>
        SaveRequest(
            request,
            VerdictMerge.Merge(
                request.CompileErrorIds,
                schedule,
                inherited,
                plans.ToDictionary(plan => plan.MutantId, _ => (MutantVerdict)new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()))
            )
        );

    /// <summary>判定の集まりを次回の継承元として保存する内容</summary>
    private static SnapshotSaveRequest SaveRequest(
        VerificationRequest request,
        IReadOnlyDictionary<MutantId, MutantVerdict> verdicts
    ) =>
        new(
            request.Mutants,
            verdicts,
            request.Baseline,
            request.Identity,
            request.Launch.TestAssemblyPath,
            request.MutatedAssemblyPath,
            request.CompileErrorIds,
            request.SnapshotPath
        );

    /// <summary>前回の保存から判定を継承する走行か。継承を求めた review の走行だけが真</summary>
    /// <remarks>strict は別の起動の判定を継承しない。同じ条件で得たことを、外部の状態まで含めて示せないため。呼び出し側の指定にかかわらずここで塞ぐ</remarks>
    private static bool Inheriting(VerificationRequest request) =>
        request.WithBaseline && request.Execution.Mode == VerificationMode.Review;

    /// <summary>前回の保存から継承できる判定の取得</summary>
    /// <remarks>入力の閉包の同一性が前回と一致する保存だけが対象で、今回の無効化、未被覆、除外の分類はこの判定で書き換えない</remarks>
    private IReadOnlyDictionary<MutantId, MutantVerdict> Inherited(VerificationRequest request) =>
        snapshots.Inherit(
            request.SnapshotPath,
            request.Identity,
            request.Mutants,
            request.Launch.TestAssemblyPath,
            request.Baseline.Coverage,
            request.Baseline.Roster
        );

    /// <summary>テストの順序を決める前回の検出テスト。前回の検出テストを先に回す指定のときだけ読み、それ以外は空</summary>
    private IReadOnlyDictionary<MutantId, string> PriorKillers(VerificationRequest request, IReadOnlyList<Mutant> alive) =>
        request.Execution.PriorKillersFirst
            ? snapshots.PriorKillers(request.SnapshotPath, alive)
            : new Dictionary<MutantId, string>();

    /// <summary>生存の再検証を要する共有 worker の計画</summary>
    private static bool NeedsSurvivorValidation(MutantPlan plan) => plan.Execution is not MutantExecution.Isolated;

    /// <summary>被覆外のテストによる間接的な検出を含む生存の再検証</summary>
    /// <remarks>新規 process で結果を確定できなければ元の生存を採らない</remarks>
    private async Task<OrchestrationResult> RevalidateSurvivorsAsync(
        VerificationRequest request,
        IReadOnlyList<MutantPlan> plans,
        OrchestrationResult executed,
        IVerdictJournal journal
    )
    {
        var survivedPlans = plans
            .Where(p => NeedsSurvivorValidation(p) && executed.Verdicts.GetValueOrDefault(p.MutantId) is MutantVerdict.Survived)
            .ToArray();
        if (survivedPlans.Length == 0)
        {
            return executed;
        }

        var suite = MutantScheduler.PassingSuite(request.Baseline);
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
                new ExecutionControl(journal.Append, request.Cancellation)
            )
            .ConfigureAwait(false);
        return executed.Overlaid(revalidated);
    }
}

/// <summary>判定確定に要る入力一式</summary>
/// <param name="Mutants">全変異</param>
/// <param name="CompileErrorIds">rollback で無効化された変異の連番</param>
/// <param name="Baseline">基準実行の観測</param>
/// <param name="Launch">worker の起動情報</param>
/// <param name="Execution">実行と判定の制御</param>
/// <param name="WithBaseline">前回の保存から判定を継承するか。review でだけ効き、strict では継承しない</param>
/// <param name="Identity">再利用の同一性。入力の閉包の同一性と全体の指紋の対。不在なら何も継承せず、保存も再利用の根拠を持たない</param>
/// <param name="MutatedAssemblyPath">変異 assembly の絶対 path</param>
/// <param name="SnapshotPath">保存 file の絶対 path</param>
/// <param name="Progress">進行を伝える通知先</param>
/// <param name="Cancellation">取り消しの要求</param>
public sealed record VerificationRequest(
    IReadOnlyList<Mutant> Mutants,
    IReadOnlySet<MutantId> CompileErrorIds,
    BaselineProfile Baseline,
    WorkerLaunchPlan Launch,
    ExecutionSettings Execution,
    bool WithBaseline,
    ReuseIdentity? Identity,
    string MutatedAssemblyPath,
    string SnapshotPath,
    Action<RunProgress> Progress,
    CancellationToken Cancellation
)
{
    /// <summary>後続の検査が最終保存する場合の追記の保持</summary>
    public bool DeferSnapshot { get; init; }
}
