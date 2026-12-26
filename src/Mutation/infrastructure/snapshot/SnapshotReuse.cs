using Mutation.Application;
using Mutation.Domain;


namespace Mutation.Infrastructure.Snapshot;

/// <summary>前回の保存から今回へ継承できる判定の算出</summary>
public static class SnapshotReuse
{
    /// <summary>入力の閉包の同一性・ファイル・変異列・テスト assembly・判定の方法・判定を決めるテストが前回と一致する変異の判定の収集</summary>
    /// <remarks>
    /// 閉包の同一性は、他のファイル、設定、参照する assembly、analyzer と generator、additional file、analyzer config、テストの補助 file の内容を含む
    /// 保存と今回のどちらかが同一性を持たなければ、一致を示せないので何も継承しない
    /// </remarks>
    /// <param name="document">前回の保存。なければ継承なし</param>
    /// <param name="query">今回の入力と観測</param>
    /// <returns>変異の連番から継承する判定への対応</returns>
    public static IReadOnlyDictionary<MutantId, MutantVerdict> Inheritable(SnapshotDocument? document, InheritanceQuery query)
    {
        var inherited = new Dictionary<MutantId, MutantVerdict>();
        if (
            document?.ClosureIdentity is null
            || document.ClosureIdentity != query.Identity?.Closure
            || document.TestAssemblyHash != SnapshotStore.HashOf(query.TestAssemblyPath)
        )
        {
            return inherited;
        }

        var tests = new DecidingTests(document, query.Baseline);
        foreach (var group in query.Mutants.GroupBy(m => m.FilePath, StringComparer.Ordinal))
        {
            var current = group.OrderBy(m => m.Id.Value).ToArray();
            if (!TryMatchFile(document, group.Key, current, out var previous))
            {
                continue;
            }

            foreach (var (mutant, saved) in current.Zip(previous.Mutants))
            {
                var replayed = query.SourceReplayed.Contains(mutant.Id);
                if (saved.SourceReplayed == replayed
                    && ToVerdict(saved) is { } verdict
                    && (verdict is MutantVerdict.CompileError || tests.Unchanged(mutant.Id, saved, replayed)))
                {
                    inherited[mutant.Id] = verdict;
                }
            }
        }

        return inherited;
    }

    /// <summary>ファイル内容と変異列が前回と完全一致するときだけの、前回の保存の取り出し</summary>
    private static bool TryMatchFile(
        SnapshotDocument document,
        string filePath,
        Mutant[] current,
        out SnapshotFile previous
    )
    {
        previous = null!;
        if (!document.Files.TryGetValue(filePath, out var saved) || !File.Exists(filePath))
        {
            return false;
        }

        if (saved.Hash != SnapshotStore.HashOf(filePath))
        {
            return false;
        }

        if (current.Length != saved.Mutants.Count || !current.Zip(saved.Mutants).All(pair => Matches(pair.First, pair.Second)))
        {
            return false;
        }

        previous = saved;
        return true;
    }

    /// <summary>判定を決めるテストの、保存時と今回の照合</summary>
    /// <remarks>
    /// 被覆を観測した変異は被覆テストが、観測できない変異と単体の source の変異は名簿の全件が判定を決める。
    /// 元で失敗するテストは検出に数えないので、元で通るテストだけを一意識別子で比べる
    /// </remarks>
    /// <param name="document">前回の保存</param>
    /// <param name="baseline">今回の元のテストの観測。観測できなければ不在</param>
    private sealed class DecidingTests(SnapshotDocument document, BaselineProfile? baseline)
    {
        /// <summary>元のテストの観測の名簿が、全件で一致するか</summary>
        private readonly bool rosterUnchanged = Passing(Enumerable.Range(0, document.BaselineTests), document.Tests)
            .SetEquals(baseline is null ? [] : Passing(baseline.Tests.Select(test => test.Index), baseline));

        /// <summary>変異一件の判定を決めるテストが一致するか</summary>
        /// <param name="id">今回の変異の連番</param>
        /// <param name="saved">保存した変異</param>
        /// <param name="replayed">単体の source で判定する変異か</param>
        public bool Unchanged(MutantId id, SnapshotMutant saved, bool replayed) =>
            (saved.CoveringTests, replayed ? null : baseline?.Coverage.ObservedCoveringTests(id)) switch
            {
                (null, null) => rosterUnchanged,
                ({ } before, { } now) => Passing(before, document.Tests).SetEquals(Passing(now, baseline!)),
                _ => false,
            };

        /// <summary>保存した名簿の位置からの、元で通るテストの識別子</summary>
        private static HashSet<string> Passing(IEnumerable<int> indexes, IReadOnlyList<SnapshotTest> tests) =>
            indexes.Select(i => tests[i]).Where(test => test.Passed).Select(test => test.Id).ToHashSet(StringComparer.Ordinal);

        /// <summary>今回の名簿の連番からの、元で通るテストの識別子</summary>
        private static HashSet<string> Passing(IEnumerable<TestIndex> indexes, BaselineProfile baseline) =>
            indexes.Where(index => baseline.Tests[index.Value].BaselinePassed).Select(baseline.Roster.Id).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>前回の保存で検出された、今回の変異と同じファイル、演算子、範囲、置換の変異の、検出テストの記録。識別子か表示名</summary>
    /// <remarks>
    /// テストの実行順の手がかりだけに使うので、ファイルの内容や入力の閉包の一致は求めない。判定の継承の条件とは別物である
    /// 同じファイルの保存で二件以上に当たる変異と、検出テストの名前を持たない検出は手がかりにしない
    /// </remarks>
    /// <param name="document">前回の保存。なければ空</param>
    /// <param name="mutants">今回の全変異</param>
    /// <returns>変異の連番から前回の検出テストの記録への対応</returns>
    public static IReadOnlyDictionary<MutantId, string> PriorKillers(SnapshotDocument? document, IReadOnlyList<Mutant> mutants)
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

            var matched = file.Mutants.Where(saved => Matches(mutant, saved)).Take(2).ToArray();
            if (matched is [{ KilledBy: { } killer } only] && VerdictNames.Restore(only.Status, killer) is MutantVerdict.Killed)
            {
                killers[mutant.Id] = killer;
            }
        }

        return killers;
    }

    /// <summary>今回の変異と保存された変異の同一性の判定</summary>
    private static bool Matches(Mutant current, SnapshotMutant previous) =>
        current.OperatorName == previous.Operator
        && current.Span == new SourceSpan(previous.Line, previous.Column, previous.EndLine, previous.EndColumn)
        && current.Replacement == previous.Replacement;

    /// <summary>継承してよい判定への復元。指定で外した変異と未判定は不在</summary>
    private static MutantVerdict? ToVerdict(SnapshotMutant previous) =>
        VerdictNames.Restore(previous.Status, previous.KilledBy, previous.KillerName, previous.Detail) switch
        {
            MutantVerdict.Ignored or MutantVerdict.Unjudged => null,
            var verdict => verdict,
        };
}
