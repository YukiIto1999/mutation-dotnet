using System.Globalization;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>量指定子の位置と回数</summary>
/// <param name="Start">量指定子の先頭の位置</param>
/// <param name="Length">遅延化の ? を含む長さ</param>
/// <param name="Minimum">最小の回数</param>
/// <param name="Maximum">最大の回数(上限がなければ不在)</param>
/// <param name="Exact">{n} の形か</param>
/// <param name="Lazy">遅延化の ? を持つか</param>
internal readonly record struct RegexQuantifier(
    int Start,
    int Length,
    int Minimum,
    int? Maximum,
    bool Exact,
    bool Lazy
);

/// <summary>文字クラスの位置と要素</summary>
/// <param name="Start">[ の位置</param>
/// <param name="Length">] までの長さ</param>
/// <param name="Negated">^ で否定しているか</param>
/// <param name="Items">要素の列</param>
internal readonly record struct RegexClass(
    int Start,
    int Length,
    bool Negated,
    IReadOnlyList<RegexClassItem> Items
);

/// <summary>文字クラスの一要素</summary>
/// <param name="Start">要素の先頭の位置</param>
/// <param name="Length">要素の長さ</param>
/// <param name="RangeEnd">両端が通常の文字の範囲なら上端の位置(それ以外は -1)</param>
internal readonly record struct RegexClassItem(int Start, int Length, int RangeEnd);

/// <summary>
/// pattern の構成要素ごとの書き換え
/// 置換の形は Stryker.NET 5.1 の regex 変異に倣ったもの
/// </summary>
internal static class RegexEdits
{
    /// <summary>範囲を除いた pattern</summary>
    internal static string Remove(string pattern, int start, int length) =>
        Replace(pattern, start, length, "");

    /// <summary>位置へ文字列を挿した pattern</summary>
    internal static string Insert(string pattern, int at, string text) =>
        Replace(pattern, at, 0, text);

    /// <summary>範囲を文字列へ置き換えた pattern</summary>
    internal static string Replace(string pattern, int start, int length, string text) =>
        string.Concat(pattern.AsSpan(0, start), text, pattern.AsSpan(start + length));

    /// <summary>文字種の略記の否定・\ の除去・文字クラスの外なら略記とその否定の和</summary>
    internal static IEnumerable<string> Shorthand(string pattern, int start, bool inClass)
    {
        var letter = pattern[start + 1];
        var negated = char.IsUpper(letter)
            ? char.ToLowerInvariant(letter)
            : char.ToUpperInvariant(letter);
        yield return Replace(pattern, start + 1, 1, new string(negated, 1));
        yield return Remove(pattern, start, 1);
        if (!inClass)
        {
            yield return Replace(
                pattern,
                start,
                2,
                string.Create(CultureInfo.InvariantCulture, $"[\\{letter}\\{negated}]")
            );
        }
    }

    /// <summary>量指定子の除去・遅延化・回数の一つ増減</summary>
    /// <remarks>回数が一つに決まる量指定子の遅延化は同じ一致になるため作成対象外</remarks>
    internal static IEnumerable<string> Quantifier(string pattern, RegexQuantifier quantifier)
    {
        var countLength = quantifier.Length - (quantifier.Lazy ? 1 : 0);
        var fixedCount = quantifier.Exact || quantifier.Maximum == quantifier.Minimum;
        IEnumerable<string> laziness =
            quantifier.Lazy || fixedCount
                ? []
                : [Insert(pattern, quantifier.Start + countLength, "?")];
        return laziness
            .Prepend(Remove(pattern, quantifier.Start, quantifier.Length))
            .Concat(
                Counts(quantifier)
                    .Select(count =>
                        Replace(pattern, quantifier.Start, countLength, CountText(count))
                    )
            );
    }

    /// <summary>文字クラスの否定の反転・任意の一文字への置換・要素の除去・範囲の端の一つ増減</summary>
    internal static IEnumerable<string> CharacterClass(string pattern, RegexClass characterClass)
    {
        var negation = NegateClass(pattern, characterClass);
        IEnumerable<string> anyCharacter =
            !characterClass.Negated && IsAnyCharacter(pattern, characterClass.Items)
                ? []
                : [Replace(pattern, characterClass.Start, characterClass.Length, @"[\w\W]")];
        return anyCharacter
            .Prepend(negation)
            .Concat(ItemRemovals(pattern, characterClass.Items))
            .Concat(
                characterClass
                    .Items.Where(item => item.RangeEnd >= 0)
                    .SelectMany(item => RangeEnds(pattern, item))
            );
    }

    /// <summary>回数の一つ増減の組(下限は 0 以上で上限は下限以上)</summary>
    private static IEnumerable<(int Minimum, int? Maximum)> Counts(RegexQuantifier quantifier)
    {
        var minimum = quantifier.Minimum;
        if (quantifier.Exact)
        {
            return [];
        }

        if (quantifier.Maximum is not { } maximum)
        {
            return minimum > 0 ? [(minimum - 1, null), (minimum + 1, null)] : [(minimum + 1, null)];
        }

        (int Minimum, int? Maximum)[] neighbours =
        [
            (minimum - 1, maximum),
            (minimum + 1, maximum),
            (minimum, maximum - 1),
            (minimum, maximum + 1),
        ];
        return neighbours.Where(count => count.Minimum >= 0 && count.Minimum <= count.Maximum);
    }

    /// <summary>回数の {n,m} か {n,} の表記</summary>
    private static string CountText((int Minimum, int? Maximum) count) =>
        string.Create(CultureInfo.InvariantCulture, $"{{{count.Minimum},{count.Maximum}}}");

    /// <summary>否定の ^ を反転した文字クラス</summary>
    private static string NegateClass(string pattern, RegexClass characterClass)
    {
        var start = characterClass.Start + 1;
        if (!characterClass.Negated)
        {
            return Insert(pattern, start, "^");
        }

        // 否定直後の文字 ^ は先頭へ移ると否定として解釈されるため escape が必要
        return pattern[start + 1] == '^'
            ? Replace(pattern, start, 2, @"\^")
            : Remove(pattern, start, 1);
    }

    /// <summary>互いに補集合の \w と \W のみからなるかの判定</summary>
    private static bool IsAnyCharacter(string pattern, IReadOnlyList<RegexClassItem> items) =>
        items.Count == 2
        && items.All(item =>
            item.Length == 2 && pattern[item.Start] == '\\' && pattern[item.Start + 1] is 'w' or 'W'
        )
        && pattern[items[0].Start + 1] != pattern[items[1].Start + 1];

    /// <summary>
    /// 要素が二つ以上のときの各要素の除去
    /// 先頭を除くと次の ^ が否定に変わる場合は先頭の除去が作成対象外
    /// </summary>
    private static IEnumerable<string> ItemRemovals(
        string pattern,
        IReadOnlyList<RegexClassItem> items
    ) =>
        items.Count < 2
            ? []
            : items
                .Where((item, index) => index > 0 || pattern[items[1].Start] != '^')
                .Select(item => Remove(pattern, item.Start, item.Length));

    /// <summary>
    /// 範囲の下端と上端の一つ増減
    /// 増減は英数字に留まり下端が上端を超えないものだけ
    /// </summary>
    private static IEnumerable<string> RangeEnds(string pattern, RegexClassItem item)
    {
        int low = pattern[item.Start];
        int high = pattern[item.RangeEnd];
        (int Index, int Value, bool Ordered)[] edits =
        [
            (item.Start, low - 1, low - 1 <= high),
            (item.Start, low + 1, low + 1 <= high),
            (item.RangeEnd, high - 1, low <= high - 1),
            (item.RangeEnd, high + 1, low <= high + 1),
        ];
        return edits
            .Where(edit =>
                edit.Ordered
                && edit.Value is >= 0 and <= 0xFFFF
                && char.IsLetterOrDigit((char)edit.Value)
            )
            .Select(edit => Replace(pattern, edit.Index, 1, new string((char)edit.Value, 1)));
    }
}
