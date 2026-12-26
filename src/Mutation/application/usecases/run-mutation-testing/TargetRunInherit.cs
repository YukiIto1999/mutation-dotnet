using System.Collections.Immutable;
using Mutation.Domain;

namespace Mutation.Application;

internal sealed partial class TargetRun
{
    /// <summary>strict で継承した判定のうち実行し直して照合する割合</summary>
    private const double AuditFraction = 0.1;

    /// <summary>継承した判定と実行し直した判定を比べる粒度</summary>
    private enum VerdictClass
    {
        /// <summary>テストが検出した</summary>
        Detected,

        /// <summary>テストが検出しなかった</summary>
        Undetected,

        /// <summary>compiler が拒否した</summary>
        Rejected,

        /// <summary>実行したが、判定を確定できなかった</summary>
        Unsettled,
    }

    /// <summary>前回の保存から継承する判定。継承を求めない走行では空</summary>
    /// <remarks>
    /// 今回の計画が実行を求めた変異と、単体の source の変異だけが継承する。
    /// 未被覆は、今回の観測でも到達を見ていない変異だけが継承する
    /// </remarks>
    private IReadOnlyDictionary<MutantId, MutantVerdict> Inherited(Judging judging, SchedulingOutcome schedule)
    {
        if (!judging.Session.Request.InheritanceRequested)
        {
            return ImmutableDictionary<MutantId, MutantVerdict>.Empty;
        }

        var replayed = judging.Replayed.Where(mutant => !SourceFallback.Excluded(judging.Session, mutant)).Select(mutant => mutant.Id).ToHashSet();
        var unreached = schedule.Plans.ToDictionary(plan => plan.MutantId, plan => plan.NoCoverageIfUnreached);
        return snapshots
            .Inherit(new InheritanceQuery(
                judging.Layout.SnapshotPath,
                judging.Target.Identity,
                [.. judging.Artifact.Mutants, .. judging.Artifact.SourceOnly],
                judging.Target.TestAssemblyPath,
                ReuseBasis(judging)) { SourceReplayed = replayed })
            .Where(pair => replayed.Contains(pair.Key)
                || (unreached.TryGetValue(pair.Key, out var unobserved) && (unobserved || pair.Value is not MutantVerdict.NoCoverage)))
            .ToDictionary();
    }

    /// <summary>保存と継承で変異ごとの被覆テストを照らし合わせる基準実行</summary>
    /// <remarks>strict の不活性対照はテストごとの被覆を採らないので、直列の対照の被覆を使う</remarks>
    private static BaselineProfile? ReuseBasis(Judging judging) =>
        judging is { Session.Request.Execution.Mode: VerificationMode.Strict, Baseline: { Walk: { } walk } baseline }
            ? new BaselineProfile(baseline.Tests, baseline.Roster, walk.Coverage, baseline.SuiteMs) { Walk = walk }
            : judging.Baseline;

    /// <summary>strict で継承した判定から、照合のために実行し直す変異の無作為な標本</summary>
    /// <remarks>review と、継承した判定が無い走行では空。標本は一件以上で、走行ごとに選び直す</remarks>
    /// <param name="mode">検査の方式</param>
    /// <param name="inherited">継承できた判定</param>
    /// <returns>実行し直す変異の連番</returns>
    private static HashSet<MutantId> AuditSample(VerificationMode mode, IReadOnlyDictionary<MutantId, MutantVerdict> inherited)
    {
        if (mode != VerificationMode.Strict)
        {
            return [];
        }

        MutantId[] ids = [.. inherited.Keys];
        Random.Shared.Shuffle(ids);
        return [.. ids.Take((int)Math.Ceiling(ids.Length * AuditFraction))];
    }

    /// <summary>実行し直した標本と継承した判定の照合。継承した判定を採ってよければ真</summary>
    /// <remarks>
    /// 判定を確かめられなかった標本は比べない。一件も比べられなければ継承を裏付けられないので採らない。
    /// 途中で止まった走行は未判定を残すので、食い違いが無ければ継承した判定を次の走行へ渡す
    /// </remarks>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="judged">標本を含む実行の判定を持つ対象結果</param>
    /// <param name="inherited">継承できた判定</param>
    /// <param name="sample">実行し直した変異</param>
    /// <param name="stopped">判定が途中で止まったか</param>
    private static bool Accepts(
        PipelineSession session, TargetResult judged, IReadOnlyDictionary<MutantId, MutantVerdict> inherited, HashSet<MutantId> sample, bool stopped)
    {
        if (sample.Count == 0)
        {
            return true;
        }

        var compared = 0;
        var mismatched = 0;
        foreach (var id in sample)
        {
            if (ClassOf(judged.Verdicts[id]) is { } observed)
            {
                compared++;
                mismatched += observed == ClassOf(inherited[id]) ? 0 : 1;
            }
        }

        if (compared > 0 || !stopped)
        {
            session.Progress(new RunProgress.InheritanceAudited(compared, mismatched));
        }

        return mismatched == 0 && (compared > 0 || stopped);
    }

    /// <summary>利用者の取り消しか入力の置き換わりで、判定が途中で止まったか</summary>
    private static bool Stopped(PipelineSession session, TargetResult judged) =>
        session.Cancellation.IsCancellationRequested
        || judged.Verdicts.Values.Any(verdict => verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.InputsChanged });

    /// <summary>照合に使う判定の粒度。実行に至らないか、機の負荷で測れなかった判定は比べられないので不在</summary>
    private static VerdictClass? ClassOf(MutantVerdict verdict) => verdict switch
    {
        MutantVerdict.Killed or MutantVerdict.TimedOut => VerdictClass.Detected,
        MutantVerdict.Survived or MutantVerdict.NoCoverage => VerdictClass.Undetected,
        MutantVerdict.CompileError => VerdictClass.Rejected,
        MutantVerdict.Unjudged
        {
            Cause: UnjudgedCause.NotRun or UnjudgedCause.Interrupted or UnjudgedCause.ContendedTimeout or UnjudgedCause.InputsChanged
        } => null,
        _ => VerdictClass.Unsettled,
    };

    /// <summary>実行しなかった変異と、確かめ直せなかった標本への、継承した判定の書き入れ</summary>
    /// <remarks>途中で止まった走行の標本は未判定のまま残し、照合を終えていないことを報告に残す</remarks>
    private static TargetResult WithInherited(TargetResult judged, IReadOnlyDictionary<MutantId, MutantVerdict> inherited, bool stopped)
    {
        var verdicts = new Dictionary<MutantId, MutantVerdict>(judged.Verdicts);
        var ids = new HashSet<MutantId>();
        foreach (var (id, verdict) in inherited)
        {
            if (!judged.Verdicts.TryGetValue(id, out var fresh) || (!stopped && fresh is MutantVerdict.Unjudged))
            {
                verdicts[id] = verdict;
                ids.Add(id);
            }
        }

        return judged with { Verdicts = verdicts, InheritedMutantIds = ids };
    }
}
