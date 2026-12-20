namespace Mutation.Domain;

/// <summary>判定に使う名簿から除くテストの trait の条件の集合</summary>
/// <remarks>
/// 条件は `key` か `key=value` で、テストの trait のどれかが key だけ、または key と value の両方で一致すれば除く。
/// 照合は大文字と小文字を区別する。除いたテストは対照でも変異の検査でも走らせず、名簿と被覆にも入れない
/// </remarks>
public sealed class TestTraitExclusion
{
    /// <summary>何も除かない既定の集合</summary>
    public static TestTraitExclusion None { get; } = new([]);

    /// <summary>正規化した条件の列からの構築</summary>
    /// <param name="patterns">`key` か `key=value` の重複のない昇順の列</param>
    private TestTraitExclusion(string[] patterns)
    {
        Patterns = patterns;
        Conditions = [.. patterns.Select(Split)];
    }

    /// <summary>`key` か `key=value` の重複のない昇順の列</summary>
    /// <value>再利用の同一性と報告に記録する条件</value>
    public IReadOnlyList<string> Patterns { get; }

    /// <summary>各条件の key と、value を指定した条件ならその value</summary>
    public IReadOnlyList<KeyValuePair<string, string?>> Conditions { get; }

    /// <summary>条件が一つも無いか</summary>
    public bool IsEmpty => Patterns.Count == 0;

    /// <summary>利用者が指定した条件の列の構文の誤り</summary>
    /// <param name="patterns">`key` か `key=value` の列。未指定なら不在</param>
    /// <returns>key が空の条件を示す説明か、誤りが無ければ不在</returns>
    public static string? Problem(IReadOnlyList<string>? patterns) =>
        patterns?.FirstOrDefault(pattern => Split(pattern).Key.Trim().Length == 0) is { } bad
            ? $"--exclude-test-trait の条件 '{bad}' の key が空。`key` か `key=value` を `,` 区切りで指定する"
            : null;

    /// <summary>条件の列の集合への正規化</summary>
    /// <param name="patterns">`key` か `key=value` の列</param>
    /// <returns>正規化した集合。列が空なら <see cref="None"/></returns>
    /// <exception cref="ArgumentException">key が空の条件を含む列を渡したときに送出</exception>
    public static TestTraitExclusion From(IReadOnlyList<string> patterns)
    {
        if (Problem(patterns) is { } problem)
        {
            throw new ArgumentException(problem, nameof(patterns));
        }

        return patterns.Count == 0 ? None : new([.. patterns.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }

    /// <summary>最初の `=` での key と value への分割。`=` が無ければ value は不在</summary>
    private static KeyValuePair<string, string?> Split(string pattern) =>
        pattern.IndexOf('=', StringComparison.Ordinal) is var at and >= 0
            ? new(pattern[..at], pattern[(at + 1)..])
            : new(pattern, null);
}
