namespace Mutation.Domain;

/// <summary>suite ごとの連番に頼らず suite をまたいで同じ変異を一つに数える同一性</summary>
internal static class SuiteMutantIdentity
{
    /// <summary>
    /// suite をまたいで一意な変異の列
    /// 同一性から列の位置への対応
    /// </summary>
    /// <remarks>
    /// 同じ変異には最初に現れた suite の内容を採用
    /// どれかの suite で静的文脈にある変異は静的文脈扱い
    /// 列の位置による連番の振り直し
    /// </remarks>
    /// <param name="suites">同じ compile を検査した suite の結果</param>
    /// <returns>
    /// 同一性から列の位置への対応
    /// 振り直した連番を持つ変異の列
    /// </returns>
    internal static (Dictionary<MutantKey, int> Positions, List<Mutant> Mutants) UniqueMutants(
        TargetResult[] suites
    )
    {
        var positions = new Dictionary<MutantKey, int>();
        var mutants = new List<Mutant>();
        foreach (var mutant in suites.SelectMany(suite => suite.Mutants))
        {
            var key = MutantKey.Of(mutant);
            if (positions.TryGetValue(key, out var position))
            {
                mutants[position] = mutants[position] with
                {
                    InStaticContext = mutants[position].InStaticContext || mutant.InStaticContext,
                };
                continue;
            }

            positions[key] = mutants.Count;
            mutants.Add(mutant with { Id = new MutantId(mutants.Count) });
        }

        return (positions, mutants);
    }

    /// <summary>一意の変異に対応する suite 内の連番の表</summary>
    internal static Dictionary<MutantKey, MutantId?> MutantIds(TargetResult suite)
    {
        var ids = new Dictionary<MutantKey, MutantId?>(suite.Mutants.Count);
        foreach (var mutant in suite.Mutants)
        {
            var key = MutantKey.Of(mutant);
            if (!ids.TryAdd(key, mutant.Id))
            {
                ids[key] = null;
            }
        }

        return ids;
    }

    /// <summary>suite をまたいで同じ変異を見分ける同一性</summary>
    /// <param name="FilePath">変異元ファイルの絶対 path</param>
    /// <param name="Span">変異元のソース上の範囲</param>
    /// <param name="OperatorName">変異を生成した演算子の名前</param>
    /// <param name="Original">変異前のコード断片</param>
    /// <param name="ReferenceKey">文書と正確な単体編集から得た変異の識別子</param>
    /// <param name="Replacement">変異後のコード断片</param>
    internal readonly record struct MutantKey(
        string FilePath,
        SourceSpan Span,
        string OperatorName,
        string Original,
        string? ReferenceKey,
        string Replacement
    )
    {
        /// <summary>変異一件の同一性</summary>
        public static MutantKey Of(Mutant mutant) =>
            new(
                mutant.FilePath,
                mutant.Span,
                mutant.OperatorName,
                mutant.Original,
                mutant.ReferenceKey,
                mutant.Replacement
            );
    }
}
