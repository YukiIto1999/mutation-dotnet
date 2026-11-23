namespace Mutation.Infrastructure.Roslyn.Operators;

// 文字クラスと括弧の読み取り
internal sealed partial class RegexPatternScanner
{
    /// <summary>文字クラスの要素ごとの読み取りと書き換えの収集</summary>
    private bool ScanClass()
    {
        var start = position;
        var cursor = start + 1;
        var negated = cursor < pattern.Length && pattern[cursor] == '^';
        cursor += negated ? 1 : 0;
        var items = new List<RegexClassItem>();
        while (cursor < pattern.Length && (pattern[cursor] != ']' || items.Count == 0))
        {
            if (ClassItem(cursor) is not { } item)
            {
                return false;
            }

            items.Add(item);
            cursor += item.Length;
        }

        if (cursor >= pattern.Length)
        {
            return false;
        }

        variants.AddRange(RegexEdits.CharacterClass(pattern, new RegexClass(start, cursor + 1 - start, negated, items)));
        return AdvanceTo(cursor + 1);
    }

    /// <summary>文字クラスの一要素。両端が通常の文字の範囲なら上端の位置を持つ</summary>
    private RegexClassItem? ClassItem(int start)
    {
        if (ClassAtomLength(start) is not { } low)
        {
            return null;
        }

        var dash = start + low;
        if (dash + 1 >= pattern.Length || pattern[dash] != '-' || pattern[dash + 1] == ']')
        {
            return new RegexClassItem(start, low, -1);
        }

        if (ClassAtomLength(dash + 1) is not { } high)
        {
            return null;
        }

        return new RegexClassItem(start, low + 1 + high, low == 1 && high == 1 ? dash + 1 : -1);
    }

    /// <summary>文字クラスの中の一文字か escape の長さ。減算と [ の入れ子は扱わない</summary>
    private int? ClassAtomLength(int start)
    {
        var character = pattern[start];
        if (character != '\\')
        {
            return character == '[' ? null : 1;
        }

        if (RegexEscapes.Length(pattern, start, inClass: true) is not { } length)
        {
            return null;
        }

        CollectClassEscape(start, pattern[start + 1], inClass: true);
        return length;
    }

    /// <summary>括弧の種類ごとの読み取り。名前のない括弧は捕捉しない括弧へ、先読みと後読みは肯否を反転</summary>
    private bool ScanGroup()
    {
        depth++;
        if (position + 1 >= pattern.Length || pattern[position + 1] != '?')
        {
            if (capturesNumberedGroups)
            {
                variants.Add(RegexEdits.Insert(pattern, position + 1, "?:"));
            }

            return AdvanceTo(position + 1);
        }

        var kind = position + 2 < pattern.Length ? pattern[position + 2] : '\0';
        var next = position + 3 < pattern.Length ? pattern[position + 3] : '\0';
        return kind switch
        {
            ':' or '>' => AdvanceTo(position + 3),
            '=' or '!' => Lookaround(position + 2),
            '<' when next is '=' or '!' => Lookaround(position + 3),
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
    private bool SkipTo(char close, int from)
    {
        var end = pattern.IndexOf(close, from);
        return end >= 0 && AdvanceTo(end + 1);
    }

    /// <summary>i、m、s の inline option。x と n は pattern の読み方を変えるため扱わない</summary>
    private bool ScanInlineOptions(int start)
    {
        var end = start;
        while (end < pattern.Length && pattern[end] is 'i' or 'm' or 's' or '-')
        {
            end++;
        }

        if (end == start || end >= pattern.Length)
        {
            return false;
        }

        if (pattern[end] == ')')
        {
            depth--;
            return AdvanceTo(end + 1);
        }

        return pattern[end] == ':' && AdvanceTo(end + 1);
    }
}
