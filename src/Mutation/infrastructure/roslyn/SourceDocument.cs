using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体変異の source 編集を作る一文書の読込時の内容の識別</summary>
/// <param name="Tree">Roslyn が解析した構文木</param>
/// <param name="RelativePath">対象 project の directory からの `/` 区切りの相対 path</param>
/// <param name="Sha256">
/// file の byte 列の SHA-256 を表す 16 進小文字
/// 読めないか byte 列の復号が構文木の text と一致しなければ不在
/// </param>
public sealed record SourceDocument(SyntaxTree Tree, string RelativePath, string? Sha256)
{
    /// <summary>構文木の元 file の byte 列の読み取りと識別の組み立て</summary>
    /// <param name="tree">file から解析した構文木</param>
    /// <param name="projectDirectory">相対 path の基点にする対象 project の directory</param>
    /// <returns>
    /// 文書の識別
    /// byte 列が構文木と食い違えば hash は不在
    /// </returns>
    public static SourceDocument Read(SyntaxTree tree, string projectDirectory)
    {
        var relative = Path.GetRelativePath(projectDirectory, tree.FilePath)
            .Replace(Path.DirectorySeparatorChar, '/');
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(tree.FilePath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new SourceDocument(tree, relative, null);
        }

        // 読込と同じ復号で一致を確認
        // 解析後に書き換わった file の hash は識別に不使用
        using var stream = new MemoryStream(bytes, writable: false);
        var decoded = SourceText.From(stream);
        return new SourceDocument(
            tree,
            relative,
            decoded.ContentEquals(tree.GetText())
                ? Convert.ToHexStringLower(SHA256.HashData(bytes))
                : null
        );
    }
}
