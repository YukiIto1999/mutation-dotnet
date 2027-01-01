using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>テストの一意識別子の一意性と要求されたテストの選択の検査</summary>
public static class TestSelection
{
    /// <summary>理由の文に並べる一意識別子の上限</summary>
    private const int SampleSize = 5;

    /// <summary>発見したテストのうち trait の除外の条件に一致しないテストの一意識別子による索引の構築</summary>
    /// <remarks>
    /// どの基盤のホストもここで名簿を決定
    /// 対照・被覆・変異の検査・隔離実行のいずれもこの名簿だけを使用
    /// </remarks>
    /// <typeparam name="T">発見したテストの型</typeparam>
    /// <param name="discovered">発見順のテスト</param>
    /// <param name="id">テストの一意識別子の取り出し</param>
    /// <param name="traits">テスト基盤が報告したテストの trait の取り出し</param>
    /// <param name="exclusion">名簿から除く trait の条件</param>
    /// <returns>除いた後の索引と除いたテストの件数</returns>
    public static (IReadOnlyList<string> Order, Dictionary<string, T> ById, int Excluded) Index<T>(
        IEnumerable<T> discovered,
        Func<T, string> id,
        Func<T, IEnumerable<KeyValuePair<string, string>>> traits,
        IReadOnlyList<ExcludedTrait> exclusion
    )
    {
        var kept = new List<T>();
        var excluded = 0;
        foreach (var test in discovered)
        {
            if (Excludes(exclusion, traits(test)))
            {
                excluded++;
            }
            else
            {
                kept.Add(test);
            }
        }

        var (order, byId) = Index(kept, id);
        return (order, byId, excluded);
    }

    /// <summary>発見したテストの一意識別子による索引の構築(重複か空の識別子があれば失敗)</summary>
    /// <remarks>同じ識別子を持つテストは要求・実行・結果のどれでも区別できないためどれかを黙って捨てずに発見を失敗させる処理</remarks>
    /// <typeparam name="T">発見したテストの型</typeparam>
    /// <param name="discovered">発見順のテスト</param>
    /// <param name="id">テストの一意識別子の取り出し</param>
    /// <returns>発見順を保った一意識別子の列と一意識別子からテストへの対応</returns>
    public static (IReadOnlyList<string> Order, Dictionary<string, T> ById) Index<T>(
        IEnumerable<T> discovered,
        Func<T, string> id
    )
    {
        var order = new List<string>();
        var byId = new Dictionary<string, T>(StringComparer.Ordinal);
        var duplicates = new List<string>();
        foreach (var test in discovered)
        {
            var key = id(test);
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new InvalidOperationException(
                    "テスト基盤が一意識別子を持たないテストを報告した"
                );
            }

            if (byId.TryAdd(key, test))
            {
                order.Add(key);
            }
            else
            {
                duplicates.Add(key);
            }
        }

        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException(
                $"テスト基盤が同じ一意識別子を複数のテストに付けたため、テストを区別できない: {Sample(duplicates.Distinct(StringComparer.Ordinal).ToArray())}"
            );
        }

        return (order, byId);
    }

    /// <summary>テストの trait のどれかが条件のどれかに一致するか</summary>
    /// <param name="exclusion">除外の条件の列(空なら除外なし)</param>
    /// <param name="traits">テスト基盤が報告したテストの trait の key と value の列</param>
    /// <returns>名簿から除くテストなら真</returns>
    private static bool Excludes(
        IReadOnlyList<ExcludedTrait> exclusion,
        IEnumerable<KeyValuePair<string, string>> traits
    ) =>
        exclusion.Count > 0
        && traits.Any(trait =>
            exclusion.Any(condition =>
                string.Equals(condition.Key, trait.Key, StringComparison.Ordinal)
                && (
                    condition.Value is null
                    || string.Equals(condition.Value, trait.Value, StringComparison.Ordinal)
                )
            )
        );

    /// <summary>要求されたテスト列が空でも重複でも未知でもないことの検査</summary>
    /// <param name="requested">要求されたテストの一意識別子の列</param>
    /// <param name="known">発見済みのテストの一意識別子か</param>
    /// <returns>選択に問題があればその理由(なければ不在)</returns>
    public static string? Problem(IReadOnlyList<string> requested, Func<string, bool> known)
    {
        if (requested.Count == 0)
        {
            return "実行するテストが一件も指定されていない";
        }

        var duplicates = requested
            .GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any())
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length > 0)
        {
            return $"同じテストが重複して指定された: {Sample(duplicates)}";
        }

        var unknown = requested.Where(id => !known(id)).ToArray();
        return unknown.Length > 0
            ? $"指定したテストが発見済みのテストにない: {Sample(unknown)}"
            : null;
    }

    /// <summary>理由の文に並べる一意識別子の抜粋</summary>
    /// <param name="ids">並べる一意識別子</param>
    /// <returns>先頭の数件と総数</returns>
    public static string Sample(IReadOnlyCollection<string> ids)
    {
        var head = string.Join(", ", ids.Take(SampleSize));
        return ids.Count > SampleSize ? $"{head} ほか計 {ids.Count} 件" : head;
    }
}
