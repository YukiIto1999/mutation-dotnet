using System.Buffers;
using System.Diagnostics;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>MTP のテスト UID から確認済みの TRX 拡張が記録する testId への厳密な写像</summary>
/// <remarks>
/// 写像の入力は UID の文字列だけで表示名は不使用
/// テスト基盤が書き換えて受け取る UID は対応の証明の対象外
/// testId が重なる UID の組は対応の証明の対象外
/// </remarks>
internal static class MtpTestIds
{
    /// <summary>TRX 拡張の assembly の file 名</summary>
    private const string TrxAssembly = "Microsoft.Testing.Extensions.TrxReport.dll";

    /// <summary>UID からの testId の導出を source で確認した TRX 拡張の版</summary>
    /// <remarks>
    /// microsoft/testfx の各 revision の TrxReportEngine は Guid.TryParse に成功した UID をその GUID のまま testId に採用
    /// 失敗した UID は GuidFromString による UTF-16LE の XxHash128 の seed 0 の big endian の 16 byte からの GUID を採用
    /// その XxHash128 は System.IO.Hashing の XxHash128 の写し
    /// </remarks>
    private static readonly HashSet<string> KnownReporters = new(StringComparer.Ordinal)
    {
        "2.2.3+35d2383f858eccdf89702de06c60ab830944f55e",
        "2.5.1+0bf77e3aedbf86f1fa16220bc951d3b52ba56763",
    };

    /// <summary>指定 UID と TRX の testId の同一性を証明できる場合の期待値</summary>
    /// <param name="testAssembly">テスト実行体の assembly の path</param>
    /// <param name="uids">テスト基盤の識別子</param>
    /// <returns>TRX の識別子に対応する入力 UID の位置か対応を証明できない失敗</returns>
    public static Result<Dictionary<string, int>, ReferenceFailure> Map(string testAssembly, IReadOnlyList<string> uids)
    {
        var path = Path.Combine(Path.GetDirectoryName(testAssembly) ?? ".", TrxAssembly);
        if (!File.Exists(path) || FileVersionInfo.GetVersionInfo(path).ProductVersion is not { } version || !KnownReporters.Contains(version))
        {
            return Result.Failed(new ReferenceFailure("uid-evidence", "UID と testId の対応を確認済みの TRX 拡張がテスト出力に無い"));
        }

        var ids = new Dictionary<string, int>(uids.Count, StringComparer.Ordinal);
        for (var position = 0; position < uids.Count; position++)
        {
            var uid = uids[position];
            if (!ReachesFilterVerbatim(uid))
            {
                return Result.Failed(new ReferenceFailure("uid-evidence", "テスト基盤が書き換えずに受け取る UID だけを厳密に照合できる"));
            }

            if (!ids.TryAdd(TestId(uid), position))
            {
                return Result.Failed(new ReferenceFailure("uid-evidence", "TRX の testId が相互に異なるテスト UID だけを厳密に照合できる"));
            }
        }

        return Result.Succeeded(ids);
    }

    /// <summary>確認済みの TRX 拡張が UID の結果に付ける testId</summary>
    /// <param name="uid">テスト基盤の識別子</param>
    /// <returns>小文字の `D` 形式の GUID</returns>
    private static string TestId(string uid)
    {
        if (Guid.TryParse(uid, out var literal))
        {
            return literal.ToString("D");
        }

        Span<byte> hash = stackalloc byte[16];
        ReadOnlySpan<byte> bytes = BitConverter.IsLittleEndian
            ? MemoryMarshal.AsBytes(uid.AsSpan()) : Encoding.Unicode.GetBytes(uid);
        XxHash128.Hash(bytes, hash);
        return new Guid(hash).ToString("D");
    }

    /// <summary>process の引数と MTP の command line の解釈を経ても同じ文字列のまま UID の filter に届く UID の判定</summary>
    /// <remarks>
    /// MTP の CommandLineParser は `@` で始まる引数を response file として展開
    /// `-` で始まる引数は option の名前として解釈
    /// option の値の前後の空白と両端を囲む引用符は除去
    /// NUL は process の引数の終端
    /// 孤立した surrogate は引数の符号化と UTF-16LE への変換で U+FFFD への置換
    /// </remarks>
    /// <param name="uid">テスト基盤の識別子</param>
    /// <returns>書き換えずに届くなら true</returns>
    private static bool ReachesFilterVerbatim(string uid) =>
        uid.Length > 0
        && uid[0] is not ('@' or '-')
        && !char.IsWhiteSpace(uid[0])
        && !char.IsWhiteSpace(uid[^1])
        && !Enclosed(uid, '\'')
        && !Enclosed(uid, '"')
        && !uid.Contains('\0', StringComparison.Ordinal)
        && WellFormed(uid);

    /// <summary>両端が同じ引用符である文字列の判定</summary>
    /// <param name="text">空でない文字列</param>
    /// <param name="quote">引用符</param>
    /// <returns>先頭と末尾が引用符なら true</returns>
    private static bool Enclosed(string text, char quote) => text[0] == quote && text[^1] == quote;

    /// <summary>孤立した surrogate を含まない UTF-16 の判定</summary>
    /// <param name="text">文字列</param>
    /// <returns>全体が Unicode scalar value の列なら true</returns>
    private static bool WellFormed(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(text, out _, out var consumed) != OperationStatus.Done)
            {
                return false;
            }

            text = text[consumed..];
        }

        return true;
    }
}
