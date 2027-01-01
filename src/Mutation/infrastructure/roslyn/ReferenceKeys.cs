using System.Globalization;
using Mutation.Domain;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体変異を schemata の連番や表示用の断片によらず識別する鍵</summary>
/// <remarks>
/// 識別の形は `相対 path@文書 hash:開始-終了:演算子:置換 hash`
/// 開始と終了は UTF-16 での最小の置換範囲
/// 鍵は分解して path や置換を取り出さず比較だけに使うもの
/// </remarks>
public static class ReferenceKeys
{
    /// <summary>文書と編集からの鍵の組み立て</summary>
    /// <param name="relativePath">対象 project の directory からの `/` 区切りの相対 path</param>
    /// <param name="documentSha256">文書の byte 列の SHA-256 の 16 進小文字</param>
    /// <param name="operatorName">候補を生成した演算子の名前</param>
    /// <param name="patch">元の文書への最小の置換</param>
    /// <returns>単体変異の鍵</returns>
    public static string Of(
        string relativePath,
        string documentSha256,
        string operatorName,
        SourcePatch patch
    ) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{relativePath}@{documentSha256}:{patch.Start}-{patch.End}:{operatorName}:{patch.Sha256}"
        );
}
