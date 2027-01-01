namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>
/// .NET の正規表現における escape の長さの読み取り
/// pattern が構築できることが前提
/// </summary>
internal static class RegexEscapes
{
    /// <summary>\ から始まる escape の長さ</summary>
    /// <param name="pattern">構築できる pattern 全体</param>
    /// <param name="start">\ の位置</param>
    /// <returns>escape の長さ(後方参照か 8 進の文字なら不在)</returns>
    internal static int? Length(string pattern, int start) =>
        pattern[start + 1] switch
        {
            'p' or 'P' => pattern.IndexOf('}', start) + 1 - start,
            'x' => 4,
            'u' => 6,
            'c' => 3,
            'k' or (>= '0' and <= '9') => null,
            _ => 2,
        };

    /// <summary>文字種の略記の文字かの判定</summary>
    /// <param name="letter">\ の次の文字</param>
    /// <returns>d・w・s とその大文字なら真</returns>
    internal static bool IsShorthand(char letter) =>
        letter is 'd' or 'D' or 'w' or 'W' or 's' or 'S';
}
