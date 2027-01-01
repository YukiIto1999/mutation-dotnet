using System.Globalization;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>.NET の正規表現の pattern を先頭から読んで変異の対象の構成要素ごとに書き換えた pattern を集める走査</summary>
/// <remarks>
/// 読むのは構築できる pattern だけ
/// 閉じ忘れや範囲外の escape は構築の検査で除外済み
/// 文字クラスの減算や後方参照を保った要素ごとの置換を証明できない構文は対象外
/// comment と条件分岐と x か n の inline option も対象外
/// </remarks>
internal sealed partial class RegexPatternScanner
{
    private readonly string pattern;
    private readonly bool capturesNumberedGroups;
    private readonly List<string> variants = [];
    private int position;

    private RegexPatternScanner(string pattern, bool capturesNumberedGroups)
    {
        this.pattern = pattern;
        this.capturesNumberedGroups = capturesNumberedGroups;
    }

    /// <summary>pattern の全構成要素の書き換えの列挙</summary>
    /// <param name="pattern">構築できる元の pattern</param>
    /// <param name="capturesNumberedGroups">名前のない括弧が捕捉するか(ExplicitCapture なら偽)</param>
    /// <returns>書き換えた pattern の列(扱わない構文を含めば不在)</returns>
    internal static IReadOnlyList<string>? Variants(string pattern, bool capturesNumberedGroups)
    {
        var scanner = new RegexPatternScanner(pattern, capturesNumberedGroups);
        while (scanner.position < pattern.Length)
        {
            if (!scanner.ScanNext())
            {
                return null;
            }
        }

        return scanner.variants;
    }

    private bool ScanNext() =>
        pattern[position] switch
        {
            '\\' => ScanEscape(),
            '[' => ScanClass(),
            '(' => ScanGroup(),
            '^' or '$' => Anchor(1),
            '*' => Quantify(1, 0, null, exact: false),
            '+' => Quantify(1, 1, null, exact: false),
            '?' => Quantify(1, 0, 1, exact: false),
            '{' => ScanBraces(),
            _ => AdvanceTo(position + 1),
        };

    private bool AdvanceTo(int next)
    {
        position = next;
        return true;
    }

    private bool Anchor(int length)
    {
        variants.Add(RegexEdits.Remove(pattern, position, length));
        return AdvanceTo(position + length);
    }

    private bool ScanEscape()
    {
        if (RegexEscapes.Length(pattern, position) is not { } length)
        {
            return false;
        }

        var letter = pattern[position + 1];
        if (letter is 'A' or 'Z' or 'z' or 'G' or 'b' or 'B')
        {
            return Anchor(length);
        }

        CollectClassEscape(position, letter, inClass: false);
        return AdvanceTo(position + length);
    }

    /// <summary>文字種の略記と Unicode 分類の書き換えの収集</summary>
    private void CollectClassEscape(int start, char letter, bool inClass)
    {
        if (RegexEscapes.IsShorthand(letter))
        {
            variants.AddRange(RegexEdits.Shorthand(pattern, start, inClass));
        }
        else if (letter is 'p' or 'P')
        {
            variants.Add(RegexEdits.Replace(pattern, start + 1, 1, letter == 'p' ? "P" : "p"));
        }
    }

    /// <summary>
    /// {n}・{n,}・{n,m} の量指定子
    /// 形が違えば文字の { としての読み取り
    /// </summary>
    private bool ScanBraces()
    {
        var close = pattern.IndexOf('}', position);
        var body =
            close < 0
                ? ReadOnlySpan<char>.Empty
                : pattern.AsSpan(position + 1, close - position - 1);
        var comma = body.IndexOf(',');
        var low = comma < 0 ? body : body[..comma];
        var high = comma < 0 ? ReadOnlySpan<char>.Empty : body[(comma + 1)..];
        if (!IsCount(low) || !(high.IsEmpty || IsCount(high)))
        {
            return AdvanceTo(position + 1);
        }

        if (low.Length > 9 || high.Length > 9)
        {
            return false;
        }

        var minimum = int.Parse(low, NumberStyles.None, CultureInfo.InvariantCulture);
        int? maximum = minimum;
        if (comma >= 0)
        {
            maximum = high.IsEmpty
                ? null
                : int.Parse(high, NumberStyles.None, CultureInfo.InvariantCulture);
        }

        return Quantify(close + 1 - position, minimum, maximum, exact: comma < 0);
    }

    private static bool IsCount(ReadOnlySpan<char> digits) =>
        !digits.IsEmpty && !digits.ContainsAnyExceptInRange('0', '9');

    /// <summary>量指定子とその遅延化の ? の書き換えの収集</summary>
    private bool Quantify(int length, int minimum, int? maximum, bool exact)
    {
        var lazy = position + length < pattern.Length && pattern[position + length] == '?';
        var quantifier = new RegexQuantifier(
            position,
            length + (lazy ? 1 : 0),
            minimum,
            maximum,
            exact,
            lazy
        );
        variants.AddRange(RegexEdits.Quantifier(pattern, quantifier));
        return AdvanceTo(position + quantifier.Length);
    }
}
