using Mutation.Domain;


namespace Mutation.Infrastructure.Snapshot;

/// <summary>前回の保存から今回へ継承できる判定の算出</summary>
public static class SnapshotReuse
{
    /// <summary>入力の閉包の同一性・ファイル・変異列・テスト assembly・被覆テスト集合が前回と一致する変異の判定の収集</summary>
    /// <remarks>
    /// 閉包の同一性は、他のファイル、設定、参照する assembly、analyzer と generator、additional file、analyzer config、テストの補助 file の内容を含む
    /// 保存と今回のどちらかが同一性を持たなければ、一致を示せないので何も継承しない
    /// </remarks>
    /// <param name="document">前回の保存。なければ継承なし</param>
    /// <param name="closureIdentity">今回の入力の閉包の同一性。入力を読めなかったときは不在</param>
    /// <param name="mutants">今回の全変異</param>
    /// <param name="testAssemblyPath">今回のテスト assembly の絶対 path</param>
    /// <param name="coverage">今回の被覆表</param>
    /// <param name="roster">今回の連番順のテストの名簿</param>
    /// <returns>変異の連番から継承する判定への対応</returns>
    public static IReadOnlyDictionary<MutantId, MutantVerdict> Inheritable(
        SnapshotDocument? document,
        string? closureIdentity,
        IReadOnlyList<Mutant> mutants,
        string testAssemblyPath,
        CoverageMap coverage,
        TestRoster roster
    )
    {
        var inherited = new Dictionary<MutantId, MutantVerdict>();
        if (
            document?.Tests is not { } savedTests
            || document.ClosureIdentity is null
            || document.ClosureIdentity != closureIdentity
            || document.TestAssemblyHash != SnapshotStore.HashOf(testAssemblyPath)
        )
        {
            return inherited;
        }

        foreach (var group in mutants.GroupBy(m => m.FilePath, StringComparer.Ordinal))
        {
            var current = group.OrderBy(m => m.Id.Value).ToArray();
            if (!TryMatchFile(document, group.Key, current, out var previous))
            {
                continue;
            }

            foreach (var (mutant, saved) in current.Zip(previous.Mutants))
            {
                var coveringUnchanged = SameTestSet(
                    saved.CoveringTests,
                    savedTests,
                    coverage.CoveringTests(mutant.Id),
                    roster
                );
                if (coveringUnchanged && ToVerdict(saved) is { } verdict)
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

    /// <summary>保存時と今回の被覆テスト集合の一意識別子での一致判定</summary>
    private static bool SameTestSet(
        IReadOnlyList<int>? savedIndexes,
        IReadOnlyList<SnapshotTest> savedTests,
        IReadOnlyList<TestIndex> currentIndexes,
        TestRoster roster
    )
    {
        if (savedIndexes is null)
        {
            return false;
        }

        var saved = savedIndexes.Select(i => savedTests[i].Id).ToHashSet(StringComparer.Ordinal);
        return saved.SetEquals(currentIndexes.Select(roster.Id));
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

    /// <summary>継承してよい判定への復元。Killed / Survived / Timeout 以外は不在</summary>
    private static MutantVerdict? ToVerdict(SnapshotMutant previous)
    {
        var verdict = VerdictNames.Restore(previous.Status, previous.KilledBy, previous.KillerName);
        return verdict is MutantVerdict.Killed or MutantVerdict.Survived or MutantVerdict.TimedOut ? verdict : null;
    }
}
