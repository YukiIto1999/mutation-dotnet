using System.Collections.Immutable;
using System.Diagnostics;
using Mutation.Domain;

namespace Mutation.Application;

internal sealed partial class TargetRun
{
    /// <summary>元のテストの観測を終えた対象一件の、判定に要る入力一式</summary>
    /// <param name="Session">実行で共有する文脈</param>
    /// <param name="Layout">対象名に対応する保存先</param>
    /// <param name="Target">準備済みの対象</param>
    /// <param name="Artifact">変異の生成成果</param>
    /// <param name="Baseline">全件が成功した元の全テストの観測</param>
    /// <param name="Launch">一括で織り込んだ変異 assembly を実行する worker の起動情報。織り込んだ assembly が無ければ不在</param>
    private sealed record Judging(
        PipelineSession Session,
        TargetLayout Layout,
        PreparedTarget Target,
        MutatedArtifact Artifact,
        BaselineProfile Baseline,
        WorkerLaunchPlan? Launch
    )
    {
        /// <summary>元のテストの観測の所要時間</summary>
        public double BaselineMs { get; init; }

        /// <summary>一括で織り込んだ assembly で判定する変異</summary>
        public IReadOnlyList<Mutant> Woven { get; } =
        [.. Artifact.Mutants.Where(mutant => !Artifact.CompileErrorIds.Contains(mutant.Id))];

        /// <summary>単体の source で判定する変異</summary>
        public IReadOnlyList<Mutant> Replayed { get; } =
        [
            .. Artifact.Mutants.Where(mutant => Artifact.CompileErrorIds.Contains(mutant.Id)),
            .. Artifact.SourceOnly,
        ];
    }

    /// <summary>前回の判定の継承、残りの判定、継承の抜き取りの照合と保存</summary>
    /// <remarks>
    /// 今回の観測だけで決まる分類 (未被覆と除外) は、前回の判定より優先する。
    /// 照合が食い違えば、継承した残りの変異も実行し、継承した判定を一件も残さない
    /// </remarks>
    /// <param name="judging">判定に要る入力一式</param>
    /// <returns>全変異の判定を持つ対象の確定結果</returns>
    private async Task<TargetResult> JudgeAsync(Judging judging)
    {
        var session = judging.Session;
        var started = Stopwatch.GetTimestamp();
        var schedule = Schedule(judging);
        var start = Start(judging, schedule);
        var audit = new InheritanceAudit(
            session.Request.Execution.Mode,
            Inherited(judging, schedule)
        );
        if (session.Request.InheritanceRequested)
        {
            session.Progress(new RunProgress.VerdictsInherited(audit.KeptCount));
        }
        if (judging.Launch is not null)
        {
            session.Progress(
                new RunProgress.ExecutionPlanned(
                    schedule.Plans.Count(plan => !audit.Keeps(plan.MutantId)),
                    schedule.NoCoverageMutants.Count,
                    schedule.ExcludedStaticMutants.Count
                )
            );
        }

        var none = ImmutableDictionary<MutantId, MutantVerdict>.Empty;
        using var journal = snapshots.Begin(Saved(judging, start, audit.Inherited));
        var record = audit.Recording(
            journal,
            observed =>
                Saved(
                    judging,
                    start with
                    {
                        Verdicts = start.Verdicts.ToImmutableDictionary().SetItems(observed),
                    },
                    none
                )
        );
        var judged = await RoundAsync(judging, schedule, start, id => !audit.Keeps(id), record)
            .ConfigureAwait(false);
        var stopped = Stopped(session, judged);
        if (audit.Accepts(judged.Verdicts, stopped, session.Progress))
        {
            journal.Commit(Saved(judging, judged, audit.Inherited));
            return Timed(started, WithInherited(judged, audit.Inherited, stopped));
        }

        // 継承した判定を信用できないので、確かめた判定だけを持つ記録に置き換えてから残りを実行する
        journal.Restart(Saved(judging, judged, none));
        judged = await RoundAsync(judging, schedule, judged, audit.Keeps, journal.Append)
            .ConfigureAwait(false);
        journal.Commit(Saved(judging, judged, none));
        return Timed(started, judged);
    }

    /// <summary>織り込んだ変異の実行計画。織り込んだ変異が無ければ空の計画</summary>
    private SchedulingOutcome Schedule(Judging judging)
    {
        var execution = judging.Session.Request.Execution;
        IReadOnlyDictionary<MutantId, string> killers = execution.PriorKillersFirst
            ? snapshots.PriorKillers(judging.Layout.SnapshotPath, judging.Woven)
            : ImmutableDictionary<MutantId, string>.Empty;
        return MutantScheduler.Plan(judging.Woven, judging.Baseline, execution, killers);
    }

    /// <summary>実行の前の対象結果。計画の算出だけで決まった判定を持つ</summary>
    private static TargetResult Start(Judging judging, SchedulingOutcome schedule)
    {
        var artifact = judging.Artifact;
        var verdicts = new Dictionary<MutantId, MutantVerdict>(
            artifact.Mutants.Count + artifact.SourceOnly.Count
        );
        foreach (var id in schedule.NoCoverageMutants)
        {
            verdicts.Add(id, new MutantVerdict.NoCoverage());
        }
        foreach (var id in schedule.ExcludedStaticMutants)
        {
            verdicts.Add(id, new MutantVerdict.Ignored());
        }

        return new TargetResult(
            judging.Layout.TargetName,
            [.. artifact.Mutants, .. artifact.SourceOnly],
            verdicts,
            judging.Baseline.Tests,
            new TargetTimings(artifact.MutateMs, artifact.CompileMs, judging.BaselineMs, 0),
            [],
            0,
            new Dictionary<MutantId, DetectionRow>(),
            judging.Target.Selection
        )
        {
            Coverage = judging.Launch is null ? null : judging.Baseline.Coverage,
            Subject = judging.Target.Subject,
            SourceMutantIds = judging.Replayed.Select(mutant => mutant.Id).ToHashSet(),
        };
    }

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

    /// <summary>次回の継承元として保存する内容。今回確定しなかった変異は継承した判定、それも無ければ未判定</summary>
    /// <param name="judging">判定に要る入力一式</param>
    /// <param name="state">判定を持つ対象結果</param>
    /// <param name="inherited">前回の保存から継承した判定</param>
    private static SnapshotSaveRequest Saved(
        Judging judging,
        TargetResult state,
        IReadOnlyDictionary<MutantId, MutantVerdict> inherited
    )
    {
        var verdicts = new Dictionary<MutantId, MutantVerdict>(state.Mutants.Count);
        foreach (var id in state.Mutants.Select(mutant => mutant.Id))
        {
            var known = state.Verdicts.GetValueOrDefault(id);
            verdicts.Add(
                id,
                known is null or MutantVerdict.Unjudged
                    ? inherited.GetValueOrDefault(id)
                        ?? known
                        ?? new MutantVerdict.Unjudged(new UnjudgedCause.NotRun())
                    : known
            );
        }

        return new SnapshotSaveRequest(
            state.Mutants,
            verdicts,
            ReuseBasis(judging),
            judging.Target.Identity,
            judging.Layout.SnapshotPath
        )
        {
            SourceReplayed = state.SourceMutantIds!,
            AddedTests = [.. state.Tests.Skip(judging.Baseline.Tests.Count)],
        };
    }

    /// <summary>判定の段階の所要時間の書き入れ</summary>
    /// <param name="started">判定の段階を始めた時刻の刻み</param>
    /// <param name="judged">判定を終えた対象結果</param>
    private static TargetResult Timed(long started, TargetResult judged) =>
        judged with
        {
            Timings = judged.Timings with
            {
                TestingMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            },
        };
}
