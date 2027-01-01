using System.Collections.Immutable;
using Mutation.Domain;

namespace Mutation.Application;

internal sealed partial class TargetRun
{
    /// <summary>
    /// 前回の保存から継承する判定
    /// 入力の同一性が一致しない理由
    /// 継承を求めない走行では空
    /// </summary>
    /// <remarks>
    /// 継承するのは今回の計画が実行を求めた変異と単体の source の変異だけ
    /// 未被覆を継承するのは今回の観測でも到達を見ていない変異だけ
    /// </remarks>
    private Inheritance Inherited(Judging judging, SchedulingOutcome schedule)
    {
        if (!judging.Session.Request.InheritanceRequested)
        {
            return new Inheritance(ImmutableDictionary<MutantId, MutantVerdict>.Empty, null);
        }

        var replayed = judging
            .Replayed.Where(mutant => !SourceFallback.Excluded(judging.Session, mutant))
            .Select(mutant => mutant.Id)
            .ToHashSet();
        var unreached = schedule.Plans.ToDictionary(
            plan => plan.MutantId,
            plan => plan.NoCoverageIfUnreached
        );
        var saved = snapshots.Inherit(
            new InheritanceQuery(
                judging.Layout.SnapshotPath,
                judging.Target.Identity,
                [.. judging.Artifact.Mutants, .. judging.Artifact.SourceOnly],
                ReuseBasis(judging)
            )
            {
                SourceReplayed = replayed,
            }
        );
        return saved with
        {
            Verdicts = saved
                .Verdicts.Where(pair =>
                    replayed.Contains(pair.Key)
                    || (
                        unreached.TryGetValue(pair.Key, out var unobserved)
                        && (unobserved || pair.Value is not MutantVerdict.NoCoverage)
                    )
                )
                .ToDictionary(),
        };
    }

    /// <summary>保存と継承で変異ごとの被覆テストを照らし合わせる基準実行</summary>
    /// <remarks>strict の不活性対照はテストごとの被覆を採らないので直列の対照の被覆を使用</remarks>
    private static BaselineProfile ReuseBasis(Judging judging) =>
        judging
            is {
                Session.Request.Execution.Mode: VerificationMode.Strict,
                Baseline: { Walk: { } walk } baseline
            }
            ? new BaselineProfile(baseline.Tests, baseline.Roster, walk.Coverage, baseline.SuiteMs)
            : judging.Baseline;

    /// <summary>利用者の取り消しか入力の置き換わりで判定が途中で止まったかどうかを示す値</summary>
    private static bool Stopped(PipelineSession session, TargetResult judged) =>
        session.Cancellation.IsCancellationRequested
        || judged.Verdicts.Values.Any(verdict =>
            verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.InputsChanged }
        );

    /// <summary>実行しなかった変異と確かめ直せなかった標本への継承した判定の書き入れ</summary>
    /// <remarks>途中で止まった走行の標本は未判定のまま残し照合を終えていないことを報告に記載</remarks>
    private static TargetResult WithInherited(
        TargetResult judged,
        IReadOnlyDictionary<MutantId, MutantVerdict> inherited,
        bool stopped
    )
    {
        var verdicts = new Dictionary<MutantId, MutantVerdict>(judged.Verdicts);
        var ids = new HashSet<MutantId>();
        foreach (var (id, verdict) in inherited)
        {
            if (
                !judged.Verdicts.TryGetValue(id, out var fresh)
                || (!stopped && fresh is MutantVerdict.Unjudged)
            )
            {
                verdicts[id] = verdict;
                ids.Add(id);
            }
        }

        return judged with
        {
            Verdicts = verdicts,
            InheritedMutantIds = ids,
        };
    }

    /// <summary>
    /// 次回の継承元として保存する内容
    /// 今回確定しなかった変異は継承した判定(それも無ければ未判定)
    /// </summary>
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
}
