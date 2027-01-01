using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>前回の保存から今回へ継承できる判定の算出</summary>
public static class SnapshotReuse
{
    /// <summary>継承する判定と一件も継承できないときの理由</summary>
    /// <param name="document">前回の保存(なければ継承なし)</param>
    /// <param name="query">今回の入力と観測</param>
    /// <returns>保存との照合の結果</returns>
    internal static Inheritance Inherit(SnapshotDocument? document, InheritanceQuery query)
    {
        var verdicts = Inheritable(document, query);
        var gap = GapOf(document, query.Identity);
        if (
            gap is null
            && verdicts.Count == 0
            && query.SourceReplayed.Count > 0
            && document is not null
            && !query.Identity.IsFailed(out _, out var identity)
        )
        {
            gap = ReplayGapOf(document, identity);
        }

        return new Inheritance(verdicts, gap);
    }

    /// <summary>入力の同一性・ファイルごとの変異列・判定の方法・判定を決めるテストが前回と一致する変異の判定の収集</summary>
    /// <remarks>
    /// 閉包の同一性に含まれるのは変異を置いた file とテスト assembly も含めた対象の compile とテストの実行に使う入力の内容
    /// file ごとの内容の個別照合なし
    /// 単体の source で判定した変異はテストと参照先の project も build し直した結果なのでそれらの入力を加えた同一性も一致するときだけ継承
    /// 保存と今回のどちらかが同一性を持たなければ一致を示せないので継承なし
    /// </remarks>
    /// <param name="document">前回の保存(なければ継承なし)</param>
    /// <param name="query">今回の入力と観測</param>
    /// <returns>変異の連番から継承する判定への対応</returns>
    public static IReadOnlyDictionary<MutantId, MutantVerdict> Inheritable(
        SnapshotDocument? document,
        InheritanceQuery query
    )
    {
        var inherited = new Dictionary<MutantId, MutantVerdict>();
        if (
            document is null
            || GapOf(document, query.Identity) is not null
            || query.Identity.IsFailed(out _, out var identity)
        )
        {
            return inherited;
        }

        var replaysMatch = ReplayGapOf(document, identity) is null;
        var tests = new DecidingTests(document, query.Baseline);
        foreach (var group in query.Mutants.GroupBy(m => m.FilePath, StringComparer.Ordinal))
        {
            var current = group.OrderBy(m => m.Id.Value).ToArray();
            if (
                !document.Files.TryGetValue(group.Key, out var previous)
                || !IsSameSequence(current, previous)
            )
            {
                continue;
            }

            foreach (var (mutant, saved) in current.Zip(previous))
            {
                var replayed = query.SourceReplayed.Contains(mutant.Id);
                if (
                    saved.SourceReplayed == replayed
                    && (!replayed || replaysMatch)
                    && ToVerdict(saved) is { } verdict
                    && (
                        verdict is MutantVerdict.CompileError
                        || tests.Unchanged(mutant.Id, saved, replayed)
                    )
                )
                {
                    inherited[mutant.Id] = verdict;
                }
            }
        }

        return inherited;
    }

    /// <summary>入力の閉包の同一性が保存時と一致しない理由(一致していれば不在)</summary>
    /// <param name="document">前回の保存(なければ不在)</param>
    /// <param name="identity">今回の再利用の同一性</param>
    /// <remarks>今回の入力を確かめられなければ今回の判定も次の走行へ継承できないので保存の有無より先にその旨を伝達</remarks>
    internal static InheritanceGap? GapOf(
        SnapshotDocument? document,
        Result<ReuseIdentity, UnverifiedInput> identity
    )
    {
        if (identity.IsFailed(out var unverified, out var current))
        {
            return new InheritanceGap.Unverifiable(unverified.Failure);
        }

        if (document is null)
        {
            return new InheritanceGap.NoSave();
        }

        if (document.ClosureIdentity is not { } saved)
        {
            return new InheritanceGap.SaveUnverified();
        }

        if (saved == current.Closure)
        {
            return null;
        }

        return document.RunIdentity == current.Run
            ? new InheritanceGap.TargetInputs()
            : new InheritanceGap.RunInputs();
    }

    /// <summary>単体の source での検査が build し直す全 project の入力の同一性が保存時と一致しない理由(一致していれば不在)</summary>
    /// <param name="document">前回の保存</param>
    /// <param name="identity">今回の再利用の同一性</param>
    internal static InheritanceGap? ReplayGapOf(SnapshotDocument document, ReuseIdentity identity)
    {
        if (identity.Replay.IsFailed(out var unverified, out var current))
        {
            return new InheritanceGap.Unverifiable(unverified.Failure);
        }

        if (document.ReplayIdentity is not { } saved)
        {
            return new InheritanceGap.SaveUnverified();
        }

        return saved == current ? null : new InheritanceGap.TargetInputs();
    }

    /// <summary>ファイル一件の変異列が件数と順番も含めて前回と一致するかの判定</summary>
    private static bool IsSameSequence(Mutant[] current, IReadOnlyList<SnapshotMutant> saved) =>
        current.Length == saved.Count
        && current.Zip(saved).All(pair => Matches(pair.First, pair.Second));

    /// <summary>判定を決めるテストについての保存時と今回の照合</summary>
    /// <remarks>
    /// 被覆を観測した変異の判定を決めるのは被覆テスト
    /// 被覆を観測できない変異と単体の source の変異の判定を決めるのは名簿の全件
    /// テストは一意識別子で比較
    /// </remarks>
    /// <param name="document">前回の保存</param>
    /// <param name="baseline">今回の元のテストの観測</param>
    private sealed class DecidingTests(SnapshotDocument document, BaselineProfile baseline)
    {
        /// <summary>元のテストの観測の名簿が全件で一致するかの判定</summary>
        private readonly bool rosterUnchanged = document
            .Tests.Take(document.BaselineTests)
            .Select(test => test.Id)
            .ToHashSet(StringComparer.Ordinal)
            .SetEquals(baseline.Roster.Ids);

        /// <summary>変異一件の判定を決めるテストが一致するか</summary>
        /// <param name="id">今回の変異の連番</param>
        /// <param name="saved">保存した変異</param>
        /// <param name="replayed">単体の source で判定する変異か</param>
        public bool Unchanged(MutantId id, SnapshotMutant saved, bool replayed) =>
            (
                saved.CoveringTests,
                replayed ? null : baseline.Coverage.ObservedCoveringTests(id)
            ) switch
            {
                (null, null) => rosterUnchanged,
                ({ } before, { } now) => before
                    .Select(index => document.Tests[index].Id)
                    .ToHashSet(StringComparer.Ordinal)
                    .SetEquals(now.Select(baseline.Roster.Id)),
                _ => false,
            };
    }

    /// <summary>前回の保存で検出された変異のうちファイル・演算子・範囲・置換が今回の変異と同じものについての検出テストの記録(識別子か表示名)</summary>
    /// <remarks>
    /// テストの実行順の手がかりだけに使うのでファイルの内容や入力の閉包の一致は不要
    /// 判定の継承の条件とは別物
    /// 同じファイルの保存で二件以上に当たる変異と検出テストの名前を持たない検出は手がかりの対象外
    /// </remarks>
    /// <param name="document">前回の保存(なければ空)</param>
    /// <param name="mutants">今回の全変異</param>
    /// <returns>変異の連番から前回の検出テストの記録への対応</returns>
    public static IReadOnlyDictionary<MutantId, string> PriorKillers(
        SnapshotDocument? document,
        IReadOnlyList<Mutant> mutants
    )
    {
        var killers = new Dictionary<MutantId, string>();
        if (document is null)
        {
            return killers;
        }

        foreach (var mutant in mutants)
        {
            if (!document.Files.TryGetValue(mutant.FilePath, out var file))
            {
                continue;
            }

            var matched = file.Where(saved => Matches(mutant, saved)).Take(2).ToArray();
            if (
                matched is [{ KilledBy: { } killer } only]
                && VerdictNames.Restore(only.Status, killer) is MutantVerdict.Killed
            )
            {
                killers[mutant.Id] = killer;
            }
        }

        return killers;
    }

    /// <summary>今回の変異と保存された変異の同一性の判定</summary>
    private static bool Matches(Mutant current, SnapshotMutant previous) =>
        current.OperatorName == previous.Operator
        && current.Span
            == new SourceSpan(previous.Line, previous.Column, previous.EndLine, previous.EndColumn)
        && current.Replacement == previous.Replacement;

    /// <summary>継承してよい判定への復元(指定で外した変異と未判定は不在)</summary>
    private static MutantVerdict? ToVerdict(SnapshotMutant previous) =>
        VerdictNames.Restore(
            previous.Status,
            previous.KilledBy,
            previous.KillerName,
            previous.Detail
        ) switch
        {
            MutantVerdict.Ignored or MutantVerdict.Unjudged => null,
            var verdict => verdict,
        };
}
