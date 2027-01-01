using System.Xml.Linq;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>VSTest と Microsoft.Testing.Platform が書く TRX からのテスト結果の読み取りの検査</summary>
public sealed class TrxResultsFacts
{
    /// <summary>`dotnet test --logger trx` が書く TRX の名前空間</summary>
    private const string Namespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    /// <summary>
    /// 成功・失敗・未実行の三件の結果
    /// 識別子は VSTest が書く GUID で表記を揃えていないもの
    /// </summary>
    private const string ThreeResults = """
        <UnitTestResult executionId="0b8b9c1e-7f60-4a8f-9a59-b2a3c0d11f01" testId="5A0E5A6C-0B7B-4C1F-9C76-2B3A1C0D9E11" testName="Calc.Adds" computerName="host" duration="00:00:00.0120000" outcome="Passed" testType="13cdc9d9-ddb5-4fa4-a97d-d965ccfc6d4b" />
        <UnitTestResult executionId="0b8b9c1e-7f60-4a8f-9a59-b2a3c0d11f02" testId="{9c3d2f10-4a5b-4c6d-8e7f-0a1b2c3d4e5f}" testName="Calc.Divides" computerName="host" duration="00:00:00.0040000" outcome="Failed" testType="13cdc9d9-ddb5-4fa4-a97d-d965ccfc6d4b"><Output><ErrorInfo><Message>Assert.Equal() Failure</Message></ErrorInfo></Output></UnitTestResult>
        <UnitTestResult executionId="0b8b9c1e-7f60-4a8f-9a59-b2a3c0d11f03" testId="c1a2b3c4-d5e6-4f70-8192-a3b4c5d6e7f8" testName="Calc.Skips" computerName="host" outcome="NotExecuted" testType="13cdc9d9-ddb5-4fa4-a97d-d965ccfc6d4b" />
        """;

    /// <summary>
    /// 三件の結果と一致する集計の名前と値
    /// VSTest が書く全ての集計
    /// </summary>
    private static readonly (string Name, string Value)[] Counters =
    [
        ("total", "3"),
        ("executed", "2"),
        ("passed", "1"),
        ("failed", "1"),
        ("error", "0"),
        ("timeout", "0"),
        ("aborted", "0"),
        ("inconclusive", "0"),
        ("passedButRunAborted", "0"),
        ("notRunnable", "0"),
        ("notExecuted", "1"),
        ("disconnected", "0"),
        ("warning", "0"),
        ("completed", "0"),
        ("inProgress", "0"),
        ("pending", "0"),
    ];

    /// <summary>集計と一致する記録は GUID の識別子を小文字の D 形式に揃えて全件を結末の分類つきで返すこと</summary>
    [Test]
    public async Task A_complete_report_returns_every_result_with_normalized_ids()
    {
        var report = TrxResults.Parse(XDocument.Parse(Report(ThreeResults)));

        await Assert.That(report?.SummaryOutcome).IsEqualTo("Failed");
        await Assert
            .That(
                string.Join(
                    ',',
                    report!.Results.Select(result =>
                        $"{result.TestId}|{result.Name}|{result.Outcome}|{result.RawOutcome}"
                    )
                )
            )
            .IsEqualTo(
                "5a0e5a6c-0b7b-4c1f-9c76-2b3a1c0d9e11|Calc.Adds|Passed|Passed,"
                    + "9c3d2f10-4a5b-4c6d-8e7f-0a1b2c3d4e5f|Calc.Divides|Failed|Failed,"
                    + "c1a2b3c4-d5e6-4f70-8192-a3b4c5d6e7f8|Calc.Skips|Skipped|NotExecuted"
            );
    }

    /// <summary>結果の添付ファイルと収集器の添付は TRX と一緒に保持する添付として気づくこと</summary>
    [Test]
    [Arguments("", false)]
    [Arguments("""<ResultFiles><ResultFile path="screen.png" /></ResultFiles>""", true)]
    [Arguments(
        """<CollectorDataEntries><Collector agentName="host" uri="datacollector://x"><UriAttachments><UriAttachment><A href="host\dump.dmp" /></UriAttachment></UriAttachments></Collector></CollectorDataEntries>""",
        true
    )]
    public async Task Attachments_are_noticed(string attachment, bool expected)
    {
        var report = TrxResults.Parse(
            XDocument.Parse(Report(ThreeResults, attachment: attachment))
        );

        await Assert.That(report?.HasAttachments).IsEqualTo(expected);
    }

    /// <summary>集計と記録が食い違うか中断・時間切れ・異常の集計が零でない記録は完全な記録として扱わないこと</summary>
    [Test]
    [Arguments("total", "4")]
    [Arguments("passed", "2")]
    [Arguments("failed", "0")]
    [Arguments("notExecuted", "0")]
    [Arguments("aborted", "1")]
    [Arguments("timeout", "1")]
    [Arguments("error", "1")]
    [Arguments("disconnected", "1")]
    [Arguments("notRunnable", "1")]
    [Arguments("passedButRunAborted", "1")]
    [Arguments("error", "")]
    public async Task Mismatched_or_abnormal_counters_make_the_report_untrusted(
        string counter,
        string value
    )
    {
        await Assert
            .That(TrxResults.Parse(XDocument.Parse(Report(ThreeResults, counter, value))))
            .IsNull();
    }

    /// <summary>識別子のない結果・集計のない記録・走行の要約のない記録は完全な記録として扱わないこと</summary>
    [Test]
    public async Task Reports_without_ids_counters_or_a_summary_are_untrusted()
    {
        var withoutId = Report(
            ThreeResults.Replace(
                """testId="c1a2b3c4-d5e6-4f70-8192-a3b4c5d6e7f8" """,
                "",
                StringComparison.Ordinal
            )
        );
        var withoutCounters =
            $"""<TestRun xmlns="{Namespace}"><Results>{ThreeResults}</Results><ResultSummary outcome="Failed" /></TestRun>""";
        var withoutSummary =
            $"""<TestRun xmlns="{Namespace}"><Results>{ThreeResults}</Results></TestRun>""";

        await Assert.That(TrxResults.Parse(XDocument.Parse(withoutId))).IsNull();
        await Assert.That(TrxResults.Parse(XDocument.Parse(withoutCounters))).IsNull();
        await Assert.That(TrxResults.Parse(XDocument.Parse(withoutSummary))).IsNull();
    }

    /// <summary>
    /// 読める file だけを結果にすること
    /// 無い file・途中で切れた file・DTD を持つ file は結果なしとすること
    /// </summary>
    [Test]
    public async Task Only_a_readable_report_file_yields_results()
    {
        var directory = Directory.CreateTempSubdirectory("trx-results-");
        try
        {
            var complete = Write(directory, "complete.trx", Report(ThreeResults));
            var truncated = Write(directory, "truncated.trx", Report(ThreeResults)[..200]);
            var withDtd = Write(
                directory,
                "dtd.trx",
                Report(ThreeResults)
                    .Replace(
                        "?>",
                        """?><!DOCTYPE TestRun [<!ENTITY id "x">]>""",
                        StringComparison.Ordinal
                    )
            );

            await Assert.That(TrxResults.Read(complete)?.Results.Count).IsEqualTo(3);
            await Assert
                .That(TrxResults.Read(Path.Combine(directory.FullName, "missing.trx")))
                .IsNull();
            await Assert.That(TrxResults.Read(truncated)).IsNull();
            await Assert.That(TrxResults.Read(withDtd)).IsNull();
        }
        finally
        {
            directory.Delete(true);
        }
    }

    /// <summary>結果と要約(集計を一つ置き換えたもの)と失敗の結果に付けた添付からなる TRX</summary>
    /// <param name="results">`Results` 直下の結果</param>
    /// <param name="counter">値を置き換える集計の名前(空なら置き換えなし)</param>
    /// <param name="value">置き換える集計の値</param>
    /// <param name="attachment">失敗の結果に付ける添付の要素(空なら添付なし)</param>
    /// <returns>TRX の文書</returns>
    private static string Report(
        string results,
        string counter = "",
        string value = "",
        string attachment = ""
    )
    {
        var counters = string.Join(
            ' ',
            Counters.Select(pair =>
                $"{pair.Name}=\"{(pair.Name == counter ? value : pair.Value)}\""
            )
        );
        var withAttachment = results.Replace(
            "<Output>",
            $"{attachment}<Output>",
            StringComparison.Ordinal
        );
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <TestRun id="3f1c2d4e-5a6b-4c7d-8e9f-0a1b2c3d4e5f" name="host 2026-12-26 08:00:00" xmlns="{Namespace}">
              <Results>{withAttachment}</Results>
              <ResultSummary outcome="Failed"><Counters {counters} /></ResultSummary>
            </TestRun>
            """;
    }

    /// <summary>一時 directory への file の書き込み</summary>
    private static string Write(DirectoryInfo directory, string name, string content)
    {
        var path = Path.Combine(directory.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }
}
