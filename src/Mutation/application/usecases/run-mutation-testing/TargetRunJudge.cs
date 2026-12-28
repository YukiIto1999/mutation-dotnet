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
        var saved = Inherited(judging, schedule);
        var audit = new InheritanceAudit(session.Request.Execution.Mode, saved.Verdicts);
        if (session.Request.InheritanceRequested)
        {
            session.Progress(new RunProgress.VerdictsInherited(audit.KeptCount, saved.Gap));
        }
        if (judging.Launch is not null)
        {
            session.Progress(
                new RunProgress.ExecutionPlanned(
                    schedule.Plans.Count(plan => !audit.Keeps(plan.MutantId)),
                    schedule.NoCoverageMutants.Count,
                    schedule.ExcludedStaticMutants.Count
                )
                {
                    SourceCandidates = judging.Replayed.Count(mutant =>
                        !audit.Keeps(mutant.Id) && !SourceFallback.Excluded(session, mutant)
                    ),
                }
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
