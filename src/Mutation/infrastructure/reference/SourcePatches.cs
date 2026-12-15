using System.Security.Cryptography;
using Microsoft.CodeAnalysis.Text;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>作業領域の文書への単体変異の編集の適用。元の符号化と BOM を保つ</summary>
public static class SourcePatches
{
    /// <summary>文書の byte 列への編集の適用</summary>
    /// <param name="bytes">文書の現在の byte 列</param>
    /// <param name="expectedSha256">候補の列挙時の文書の SHA-256</param>
    /// <param name="patch">元の文書への最小の置換</param>
    /// <returns>編集後の byte 列か、適用できない理由</returns>
    public static (byte[]? Mutated, string? Failure) Apply(byte[] bytes, string expectedSha256, ReferencePatch patch)
    {
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), expectedSha256, StringComparison.Ordinal))
        {
            return (null, "文書の内容が候補の列挙時と異なる");
        }

        using var stream = new MemoryStream(bytes, writable: false);
        var text = SourceText.From(stream);
        var encoding = text.Encoding ?? new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var preamble = encoding.GetPreamble();
        var prefix = bytes.AsSpan().StartsWith(preamble) ? preamble : [];
        if (!bytes.AsSpan().SequenceEqual([.. prefix, .. encoding.GetBytes(text.ToString())]))
        {
            return (null, $"文書を {encoding.WebName} で復号して同じ byte 列へ戻せない");
        }

        if (patch.Start < 0 || patch.Length < 0 || patch.Start + patch.Length > text.Length)
        {
            return (null, "置換の範囲が文書の外にある");
        }

        var mutated = text.WithChanges(new TextChange(new TextSpan(patch.Start, patch.Length), patch.Text));
        return ([.. prefix, .. encoding.GetBytes(mutated.ToString())], null);
    }
}
