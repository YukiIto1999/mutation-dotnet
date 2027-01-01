using System.Security.Cryptography;
using Microsoft.CodeAnalysis.Text;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>
/// 作業領域の文書に対する単体変異の編集の適用
/// 元の符号化と BOM の保持
/// </summary>
public static class SourcePatches
{
    /// <summary>文書の byte 列への編集の適用</summary>
    /// <param name="bytes">文書の現在の byte 列</param>
    /// <param name="expectedSha256">候補の列挙時の文書の SHA-256</param>
    /// <param name="patch">同じ文書から作った最小の置換</param>
    /// <returns>編集後の byte 列か適用できない理由</returns>
    public static Result<byte[], ReferenceFailure> Apply(
        byte[] bytes,
        string expectedSha256,
        ReferencePatch patch
    )
    {
        if (
            !string.Equals(
                Convert.ToHexStringLower(SHA256.HashData(bytes)),
                expectedSha256,
                StringComparison.Ordinal
            )
        )
        {
            return Result.Failed(new ReferenceFailure("apply", "文書の内容が候補の列挙時と異なる"));
        }

        using var stream = new MemoryStream(bytes, writable: false);
        var text = SourceText.From(stream);
        var encoding = text.Encoding!;
        var preamble = encoding.GetPreamble();
        var prefix = bytes.AsSpan().StartsWith(preamble) ? preamble : [];
        if (!bytes.AsSpan().SequenceEqual([.. prefix, .. encoding.GetBytes(text.ToString())]))
        {
            return Result.Failed(
                new ReferenceFailure(
                    "apply",
                    $"文書を {encoding.WebName} で復号して同じ byte 列へ戻せない"
                )
            );
        }

        var mutated = text.WithChanges(
            new TextChange(new TextSpan(patch.Start, patch.Length), patch.Text)
        );
        return Result.Succeeded<byte[]>([.. prefix, .. encoding.GetBytes(mutated.ToString())]);
    }
}
