namespace Mutation.Infrastructure.Roslyn.Operators;

// 文字クラスと括弧の読み取り
internal sealed partial class RegexPatternScanner
{
    /// <summary>文字クラスの要素ごとの読み取りと書き換えの収集</summary>
    private bool ScanClass()
    {
        var start = position;
        var cursor = start + 1;
        var negated = pattern[cursor] == '^';
        cursor += negated ? 1 : 0;
        var items = new List<RegexClassItem>();
        while (pattern[cursor] != ']' || items.Count == 0)
        {
            if (ClassItem(cursor) is not { } item)
            {
                return false;
            }

            items.Add(item);
            cursor += item.Length;
        }

        variants.AddRange(
            RegexEdits.CharacterClass(
                pattern,
                new RegexClass(start, cursor + 1 - start, negated, items)
            )
        );
        return AdvanceTo(cursor + 1);
    }

    /// <summary>
    /// 文字クラスの一要素
    /// 両端が通常の文字の範囲なら上端の位置を持つ要素
    /// </summary>
    private RegexClassItem? ClassItem(int start)
    {
        if (ClassAtomLength(start) is not { } low)
        {
            return null;
        }

        var dash = start + low;
        if (pattern[dash] != '-' || pattern[dash + 1] == ']')
        {
            return new RegexClassItem(start, low, -1);
        }

        if (ClassAtomLength(dash + 1) is not { } high)
        {
            return null;
        }

        return new RegexClassItem(start, low + 1 + high, low == 1 && high == 1 ? dash + 1 : -1);
    }

    /// <summary>
    /// 文字クラスの中の一文字か escape の長さ
    /// - に続く [ の減算と [: は対象外
    /// </summary>
    private int? ClassAtomLength(int start)
    {
        var character = pattern[start];
        if (character != '\\')
        {
            return character == '[' && (pattern[start - 1] == '-' || pattern[start + 1] == ':')
                ? null
                : 1;
        }

        if (RegexEscapes.Length(pattern, start) is not { } length)
        {
            return null;
        }

        CollectClassEscape(start, pattern[start + 1], inClass: true);
        return length;
    }

    /// <summary>
    /// 括弧の種類ごとの読み取り
    /// 名前のない括弧は捕捉しない括弧への書き換え
    /// 先読みと後読みは肯否の反転
    /// </summary>
    private bool ScanGroup()
    {
        if (pattern[position + 1] != '?')
        {
            if (capturesNumberedGroups)
            {
                variants.Add(RegexEdits.Insert(pattern, position + 1, "?:"));
            }

            return AdvanceTo(position + 1);
        }

        return pattern[position + 2] switch
        {
            ':' or '>' => AdvanceTo(position + 3),
            '=' or '!' => Lookaround(position + 2),
            '<' when pattern[position + 3] is '=' or '!' => Lookaround(position + 3),
            '<' => SkipTo('>', position + 3),
            '\'' => SkipTo('\'', position + 3),
            _ => ScanInlineOptions(position + 2),
        };
    }

    /// <summary>先読みと後読みの肯否の反転の収集</summary>
    private bool Lookaround(int sign)
    {
        variants.Add(RegexEdits.Replace(pattern, sign, 1, pattern[sign] == '=' ? "!" : "="));
        return AdvanceTo(sign + 1);
    }

    /// <summary>名前付きの括弧の名前の読み飛ばし</summary>
    private bool SkipTo(char close, int from) => AdvanceTo(pattern.IndexOf(close, from) + 1);

    /// <summary>
    /// i・m・s の inline option
    /// x と n は pattern の読み方を変えるため対象外
    /// </summary>
    private bool ScanInlineOptions(int start)
    {
        var end = start;
        while (pattern[end] is 'i' or 'm' or 's' or '-')
        {
            end++;
        }

        return end > start && pattern[end] is ')' or ':' && AdvanceTo(end + 1);
    }
}
