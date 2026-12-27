using System.Xml;
using System.Xml.Linq;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>TRX の結果 file から読んだテストごとの結果と、走行全体の結末</summary>
/// <param name="Results">識別子ごとに一件へ畳んだテストの結果</param>
/// <param name="SummaryOutcome">`ResultSummary` の結末。無ければ不在</param>
public sealed record TrxReport(IReadOnlyList<NativeTestResult> Results, string? SummaryOutcome)
{
    /// <summary>結果 directory 内で TRX と一緒に保持する添付ファイルの有無</summary>
    internal bool HasAttachments { get; init; }
}

/// <summary>VSTest と Microsoft.Testing.Platform が書く TRX の読み取り</summary>
/// <remarks>端末出力の文字列は読まず、テスト基盤が記録した識別子と結末だけを判定の根拠にする</remarks>
public static class TrxResults
{
    /// <summary>値が零でないと正常に完了したとみなせない集計</summary>
    private static readonly string[] AbnormalCounters =
    [
        "aborted",
        "timeout",
        "error",
        "disconnected",
        "notRunnable",
        "passedButRunAborted",
    ];

    /// <summary>結果 file の読み取り</summary>
    /// <param name="path">TRX の path</param>
    /// <returns>結果か、file が無いか読めなければ不在</returns>
    public static TrxReport? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var reader = XmlReader.Create(
                path,
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }
            );
            return Parse(XDocument.Load(reader));
        }
        catch (Exception error)
            when (error is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>TRX の完了記録と `Results` 直下に記録した結果の照合</summary>
    /// <param name="document">TRX の文書</param>
    /// <returns>完全な記録であれば結果</returns>
    public static TrxReport? Parse(XDocument document)
    {
        if (document.Root is not { } root)
        {
            return null;
        }

        var ns = root.Name.Namespace;
        var entries = root.Elements(ns + "Results")
            .Elements(ns + "UnitTestResult")
            .Select(element =>
                (
                    Id: element.Attribute("testId")?.Value,
                    Name: element.Attribute("testName")?.Value ?? "",
                    Outcome: element.Attribute("outcome")?.Value ?? ""
                )
            )
            .ToArray();
        if (entries.Any(entry => string.IsNullOrEmpty(entry.Id)))
        {
            return null;
        }

        var results = entries
            .Select(entry => new NativeTestResult(
                NormalizeId(entry.Id!),
                entry.Name,
                Classify(entry.Outcome),
                entry.Outcome
            ))
            .ToArray();
        var summary = root.Element(ns + "ResultSummary");
        return summary is not null && Complete(summary, results)
            ? new TrxReport(results, summary.Attribute("outcome")?.Value)
            {
                HasAttachments = root.Descendants()
                    .Any(node => node.Name.LocalName is "ResultFile" or "UriAttachment"),
            }
            : null;
    }

    /// <summary>GUID の識別子の表記の統一。GUID でなければそのまま</summary>
    /// <param name="id">記録された識別子</param>
    /// <returns>GUID なら小文字の `D` 形式</returns>
    public static string NormalizeId(string id) =>
        Guid.TryParse(id, out var guid) ? guid.ToString("D") : id;

    /// <summary>記録された結末の名前の分類</summary>
    /// <param name="outcome">TRX の `outcome`</param>
    /// <returns>結末の分類</returns>
    public static NativeTestOutcome Classify(string outcome) =>
        outcome switch
        {
            "Passed" => NativeTestOutcome.Passed,
            "Failed" => NativeTestOutcome.Failed,
            "NotExecuted" => NativeTestOutcome.Skipped,
            _ => NativeTestOutcome.Abnormal,
        };

    /// <summary>全件の記録が集計と一致して走行全体の異常が無いことの確認</summary>
    private static bool Complete(XElement summary, NativeTestResult[] results)
    {
        var ns = summary.Name.Namespace;
        var counters = summary.Element(ns + "Counters");
        return counters is not null
            && Counter(counters, "total") == results.Length
            && Counter(counters, "passed")
                == results.Count(result => result.Outcome == NativeTestOutcome.Passed)
            && Counter(counters, "failed")
                == results.Count(result => result.Outcome == NativeTestOutcome.Failed)
            && Counter(counters, "notExecuted")
                == results.Count(result => result.Outcome == NativeTestOutcome.Skipped)
            && AbnormalCounters.All(name => Counter(counters, name) == 0);
    }

    /// <summary>記録がないか数値でない集計は不在</summary>
    private static int? Counter(XElement counters, string name) =>
        int.TryParse(
            counters.Attribute(name)?.Value,
            System.Globalization.CultureInfo.InvariantCulture,
            out var count
        )
            ? count
            : null;
}
