using System.Diagnostics;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>TRX にそのまま残る MTP の GUID 形式の UID に限定した厳密な照合</summary>
internal static class MtpTestIds
{
    /// <summary>TRX 拡張の assembly の file 名</summary>
    private const string TrxAssembly = "Microsoft.Testing.Extensions.TrxReport.dll";

    /// <summary>Guid.TryParse に成功した UID がそのまま testId になることを確認した TRX 拡張の版</summary>
    /// <remarks>microsoft/testfx の各 revision の TrxReportEngine にある、UID からの testId の導出に基づく版</remarks>
    private static readonly HashSet<string> KnownReporters = new(StringComparer.Ordinal)
    {
        "2.2.3+35d2383f858eccdf89702de06c60ab830944f55e",
        "2.5.1+0bf77e3aedbf86f1fa16220bc951d3b52ba56763",
    };

    /// <summary>指定 UID と TRX の testId の同一性を証明できる場合の期待値</summary>
    /// <param name="testAssembly">テスト実行体の assembly の path</param>
    /// <param name="uids">テスト基盤の識別子</param>
    /// <returns>testId の集合か、対応を証明できない失敗</returns>
    public static Result<IReadOnlySet<string>, ReferenceFailure> Map(string testAssembly, IReadOnlyList<string> uids)
    {
        var path = Path.Combine(Path.GetDirectoryName(testAssembly) ?? ".", TrxAssembly);
        if (!File.Exists(path) || FileVersionInfo.GetVersionInfo(path).ProductVersion is not { } version || !KnownReporters.Contains(version))
        {
            return Result.Failed(new ReferenceFailure("uid-evidence", "UID と testId の対応を確認済みの TRX 拡張がテスト出力に無い"));
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var uid in uids)
        {
            if (!Guid.TryParse(uid, out var id) || !ids.Add(id.ToString("D")))
            {
                return Result.Failed(new ReferenceFailure("uid-evidence", "GUID 形式で相互に異なるテスト UID だけを厳密に照合できる"));
            }
        }

        return Result.Succeeded<IReadOnlySet<string>>(ids);
    }
}
