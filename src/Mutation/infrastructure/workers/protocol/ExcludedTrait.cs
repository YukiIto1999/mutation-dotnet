namespace Mutation.Protocol;

/// <summary>発見したテストを名簿から除く trait の条件一つ</summary>
/// <remarks>key と value は大文字と小文字を区別して一致させる</remarks>
/// <param name="Key">一致させる trait の key</param>
/// <param name="Value">一致させる trait の value。不在なら key だけで一致させる</param>
public sealed record ExcludedTrait(string Key, string? Value = null)
{
    /// <summary>テストの trait のどれかが条件のどれかに一致するか</summary>
    /// <param name="exclusion">除外の条件の列。空なら何も除かない</param>
    /// <param name="traits">テスト基盤が報告したテストの trait の key と value の列</param>
    /// <returns>名簿から除くテストなら真</returns>
    public static bool Excludes(IReadOnlyList<ExcludedTrait> exclusion, IEnumerable<KeyValuePair<string, string>> traits) =>
        exclusion.Count > 0
        && traits.Any(trait => exclusion.Any(condition =>
            string.Equals(condition.Key, trait.Key, StringComparison.Ordinal)
            && (condition.Value is null || string.Equals(condition.Value, trait.Value, StringComparison.Ordinal))));
}
