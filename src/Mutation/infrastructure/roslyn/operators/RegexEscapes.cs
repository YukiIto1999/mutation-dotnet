using System.Buffers;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>.NET の正規表現の escape の長さの読み取り</summary>
internal static class RegexEscapes
{
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>\ から始まる escape の長さ</summary>
    /// <param name="pattern">pattern 全体</param>
    /// <param name="start">\ の位置</param>
    /// <param name="inClass">文字クラスの中か</param>
    /// <returns>escape の長さ。誤りか扱わない escape なら不在</returns>
    internal static int? Length(string pattern, int start, bool inClass)
    {
        if (start + 1 >= pattern.Length)
        {
            return null;
        }

        var letter = pattern[start + 1];
        return letter switch
        {
            'p' or 'P' => 2 + Delimited(pattern, start + 2, '{', '}'),
            'x' => 2 + Hex(pattern, start + 2, 2),
            'u' => 2 + Hex(pattern, start + 2, 4),
            'c' when start + 2 < pattern.Length => 3,
            'd' or 'D' or 'w' or 'W' or 's' or 'S' or 'a' or 'b' or 'e' or 'f' or 'n' or 'r' or 't' or 'v' => 2,
            'A' or 'Z' or 'z' or 'G' or 'B' when !inClass => 2,
            _ when char.IsLetterOrDigit(letter) => null,
            _ => 2,
        };
    }

    /// <summary>文字種の略記の文字かの判定</summary>
    /// <param name="letter">\ の次の文字</param>
    /// <returns>d、w、s とその大文字なら真</returns>
    internal static bool IsShorthand(char letter) => letter is 'd' or 'D' or 'w' or 'W' or 's' or 'S';

    /// <summary>開き記号から閉じ記号までの長さ</summary>
    private static int? Delimited(string pattern, int start, char open, char close)
    {
        if (start >= pattern.Length || pattern[start] != open)
        {
            return null;
        }

        var end = pattern.IndexOf(close, start + 1);
        return end < 0 ? null : end - start + 1;
    }

    /// <summary>16 進の桁が count 桁そろうときの長さ</summary>
    private static int? Hex(string pattern, int start, int count) =>
        start + count <= pattern.Length && !pattern.AsSpan(start, count).ContainsAnyExcept(HexDigits) ? count : null;
}
