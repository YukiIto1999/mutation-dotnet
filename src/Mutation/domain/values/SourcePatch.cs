using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Mutation.Domain;

/// <summary>単体変異を元の文書へ直接当てる最小の text 置換</summary>
/// <param name="Start">元の文書での置換の開始位置(UTF-16)</param>
/// <param name="Length">元の文書で置き換える長さ(UTF-16)</param>
/// <param name="Text">挿入する text</param>
public sealed record SourcePatch(int Start, int Length, string Text)
{
    /// <summary>元の文書での置換の終了位置(UTF-16、排他)</summary>
    public int End => Start + Length;

    /// <summary>変異後の文書での挿入した text の終了位置(UTF-16、排他)</summary>
    public int MutatedEnd => Start + Text.Length;

    /// <summary>置換の位置と挿入 text の SHA-256 の 16 進小文字</summary>
    public string Sha256 => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{Start}:{Length}\n{Text}"))));
}
