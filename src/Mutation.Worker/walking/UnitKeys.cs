namespace Mutation.Worker;

/// <summary>テストの一意識別子から、テストの属する単位と範囲の名前への対応</summary>
/// <remarks>どの範囲も <paramref name="Unit"/> を分けない。<paramref name="Blocks"/> の内側の範囲は外側の範囲に収まる</remarks>
/// <param name="Unit">fixture の寿命と宣言した順を保つ最小の単位</param>
/// <param name="Range">短い単位を束ねてよい範囲</param>
/// <param name="Blocks">テスト基盤が続けて走らせる範囲。外側から並べる。テストを並列に走らせ、どの順でも起こる基盤では空</param>
public sealed record UnitKeys(
    Func<string, string> Unit,
    Func<string, string> Range,
    IReadOnlyList<Func<string, string>> Blocks
)
{
    /// <summary>最も内側の、基盤が続けて走らせる範囲。無ければ最小の単位</summary>
    public Func<string, string> Innermost => Blocks.Count == 0 ? Unit : Blocks[^1];

    /// <summary>fixture を共有する範囲と順を宣言した範囲を、どの範囲でも分けない対応</summary>
    /// <param name="ids">走らせるテストの一意識別子</param>
    /// <param name="scopes">一意識別子から、テストの属する分けられない範囲の名前への対応</param>
    /// <param name="range">一意識別子から、短い単位を束ねてよい範囲の名前への対応</param>
    /// <param name="blocks">一意識別子から、テスト基盤が続けて走らせる範囲の名前への対応。外側から並べる</param>
    /// <returns>分けられない範囲を併合した対応</returns>
    public static UnitKeys Merged(
        IReadOnlyList<string> ids,
        Func<string, IEnumerable<string>> scopes,
        Func<string, string> range,
        IReadOnlyList<Func<string, string>> blocks
    )
    {
        var found = ids.Distinct(StringComparer.Ordinal)
            .ToDictionary(id => id, id => scopes(id).ToArray(), StringComparer.Ordinal);
        return new(Merge(id => id), Merge(range), [.. blocks.Select(Merge)]);

        Func<string, string> Merge(Func<string, string> key) =>
            WalkOrder.Merge(ids, key, id => found[id]);
    }

    /// <summary>単位を束ねも続けもしない対応</summary>
    /// <param name="key">一意識別子から単位の名前への対応</param>
    /// <returns>最小の単位だけを持つ対応</returns>
    public static UnitKeys Fixed(Func<string, string> key) => new(key, key, []);
}
