using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>worker が観測した xunit v2 のテスト UID から VSTest の xunit adapter での全件実行時に TRX が記録する testId への厳密な写像</summary>
/// <remarks>
/// 写像の入力は UID の文字列と adapter の executor の URI だけで表示名は不使用
/// worker の HostSelection はテスト assembly の隣に xunit.core.dll があれば XunitTestHost を選択
/// このホストが使う識別子は ITestCase.UniqueID
/// 読み込む xunit の adapter が同じ directory に一つだけありその file 名と版が確認済みのときだけ導出
/// それ以外の起動は導出の対象外
/// testId が重なる UID の組は対応の証明の対象外
/// adapter の発見の設定 (theory の事前展開など) が worker と異なれば UID の集合が一致しないため照合側が未判定として処理
/// </remarks>
internal static class XunitVstestTestIds
{
    /// <summary>worker が xunit v2 のホストを選ぶ根拠の assembly の file 名</summary>
    private const string XunitCore = "xunit.core.dll";

    /// <summary>VSTest が test adapter として読む xunit の adapter の file 名の形</summary>
    private const string AdapterPattern = "xunit.runner.visualstudio*.testadapter.dll";

    /// <summary>識別子の導出で stack に置く符号化の上限の byte 数</summary>
    /// <remarks>41 文字の URI と 40 文字の SHA-1 の UID を符号化した 162 byte を収める大きさ</remarks>
    private const int StackBytes = 256;

    /// <summary>UID からの TestCase.Id の導出を source で確認した adapter の ProductVersion</summary>
    /// <remarks>
    /// 比較対象は xunit/visualstudio.xunit の tag 2.4.5 と配布 binary の commit 1caef2f33e
    /// 両版で Sinks/VsDiscoverySink.cs と Constants.cs はそれぞれ同じ blob
    /// CreateVsTestCase が TestCase.Id に設定する値は GuidFromString(uri + descriptor.UniqueID)
    /// GuidFromString は文字列を UTF-16LE にしたときの SHA-1 の先頭 16 byte から Guid(byte[]) を作成
    /// 実行時は発見した各 UniqueID の TestCase を結果に付けて重複した UniqueID は後のものを実行対象から除外
    /// </remarks>
    private const string KnownVersion = "2.4.5+1caef2f33e";

    /// <summary>版を確認済みの adapter の file 名からその build の Constants.ExecutorUri の文字列表現への対応</summary>
    /// <remarks>
    /// 使用する URI は net462 の build では NETFRAMEWORK・netcoreapp3.1 の build では NETCOREAPP
    /// どちらの URI も Uri.ToString() で表記は不変
    /// </remarks>
    private static readonly Dictionary<string, string> ExecutorUris = new(StringComparer.Ordinal)
    {
        ["xunit.runner.visualstudio.dotnetcore.testadapter.dll"] =
            "executor://xunit/VsTestRunner2/netcoreapp",
        ["xunit.runner.visualstudio.testadapter.dll"] = "executor://xunit/VsTestRunner2/net",
    };

    /// <summary>配備したテスト出力で xunit v2 の UID と TRX の testId の同一性を証明できる場合の期待値</summary>
    /// <param name="testAssembly">テスト assembly の path</param>
    /// <param name="uids">worker が観測した xunit v2 の UID</param>
    /// <returns>TRX の識別子に対応する入力 UID の位置か対応を証明できない失敗(導出を確認していない出力では不在)</returns>
    public static Result<Dictionary<string, int>, ReferenceFailure>? Map(
        string testAssembly,
        IReadOnlyList<string> uids
    )
    {
        if (ExecutorUri(Path.GetDirectoryName(testAssembly)!) is not { } executor)
        {
            return null;
        }

        var ids = new Dictionary<string, int>(uids.Count, StringComparer.Ordinal);
        for (var position = 0; position < uids.Count; position++)
        {
            if (!ids.TryAdd(TestId(executor, uids[position]), position))
            {
                return Result.Failed(
                    new ReferenceFailure(
                        "uid-evidence",
                        "TRX の testId が相互に異なるテスト UID だけを厳密に照合できる"
                    )
                );
            }
        }

        return Result.Succeeded(ids);
    }

    /// <summary>確認済みの adapter の build が TestCase.Id の導出に使う executor の URI</summary>
    /// <param name="directory">テスト assembly の directory</param>
    /// <returns>xunit.core.dll があり xunit の adapter が一つだけでその版が確認済みなら URI(それ以外は不在)</returns>
    private static string? ExecutorUri(string directory)
    {
        if (!File.Exists(Path.Combine(directory, XunitCore)))
        {
            return null;
        }

        var adapters = Directory.GetFiles(
            directory,
            AdapterPattern,
            new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }
        );
        return
            adapters.Length == 1
            && ExecutorUris.TryGetValue(Path.GetFileName(adapters[0]), out var executor)
            && FileVersionInfo.GetVersionInfo(adapters[0]).ProductVersion == KnownVersion
            ? executor
            : null;
    }

    /// <summary>確認済みの adapter が UID のテストに付けて TRX logger が testId に記録する識別子</summary>
    /// <remarks>
    /// adapter は `uri + UniqueID` を Encoding.Unicode で符号化
    /// URI は ASCII なので URI と UID を別々に符号化して連ねた byte 列は連結後に符号化した結果と一致
    /// 符号化の結果が <see cref="StackBytes"/> 以下なら stack に書き込み
    /// 上限を超えたときの書き込み先は符号化の結果と同じ長さの配列
    /// </remarks>
    /// <param name="executorUri">adapter の executor の URI の文字列表現</param>
    /// <param name="uid">xunit v2 の ITestCase.UniqueID</param>
    /// <returns>小文字の `D` 形式の GUID</returns>
    [SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "adapter が付ける識別子の再現であり、秘匿や改竄検出には使わない"
    )]
    [SuppressMessage(
        "Security Hotspot",
        "S4790:Using weak hashing algorithms is security-sensitive",
        Justification = "xunit.runner.visualstudio 2.4.5 の GuidFromString が TestCase.Id に使う SHA-1 の再現であり、秘匿や改竄検出には使わない"
    )]
    internal static string TestId(string executorUri, string uid)
    {
        var length =
            Encoding.Unicode.GetByteCount(executorUri) + Encoding.Unicode.GetByteCount(uid);
        Span<byte> data = length <= StackBytes ? stackalloc byte[StackBytes] : new byte[length];
        var written = Encoding.Unicode.GetBytes(executorUri.AsSpan(), data);
        written += Encoding.Unicode.GetBytes(uid.AsSpan(), data[written..]);
        Span<byte> hash = stackalloc byte[SHA1.HashSizeInBytes];
        SHA1.HashData(data[..written], hash);
        return new Guid(hash[..16]).ToString("D");
    }
}
