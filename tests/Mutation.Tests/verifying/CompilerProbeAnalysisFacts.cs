extern alias compilerProbe;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mutation.Protocol;
using TUnit.Core;
using ProbeLoop = compilerProbe::Mutation.CompilerProbe.ProbeLoop;

namespace Mutation.Tests;

/// <summary>compiler の検査器が csc と同じ analyzer と抑止器と診断の重さで編集を判定することの検査</summary>
/// <remarks>
/// 検査用の analyzer が数値 42 の literal に出す警告 SV0001
/// 呼ばれない private method に対して compilation の終わりで出す警告 SV0002
/// 抑止器が抑えるのは method `Quiet` の中の SV0001
/// csc の引数は `/warnaserror+` で警告を error に昇格
/// </remarks>
public sealed partial class CompilerProbeAnalysisFacts
{
    /// <summary>対象の source</summary>
    private const string Subject = """
        namespace Sample;

        public static class Subject
        {
            public static int Pick(int value)
            {
                if (value > 0)
                {
                    return Helper(value);
                }

                return 1;
            }

            public static int Quiet(int value)
            {
                return value + 1;
            }

            private static int Helper(int value) => value * 2;
        }
        """;

    /// <summary>compiler が受け入れ analyzer の昇格した警告だけが拒む編集を検査器が error として返すことの検査</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_edit_only_a_promoted_analyzer_warning_rejects_is_an_error()
    {
        var (opened, edited) = await ProbeAsync("return 1;", "return 42;");

        await Assert.That(opened.Failure).IsNull();
        await Assert.That(edited.Failure).IsNull();
        await Assert.That(edited.Errors!.Select(error => error.Id)).IsEquivalentTo(["SV0001"]);
    }

    /// <summary>警告を昇格する設定でも編集で発生した analyzer の例外は拒否の証拠にならないこと</summary>
    [Test]
    public async Task An_analyzer_exception_leaves_the_edit_undecided()
    {
        var (opened, edited) = await ProbeAsync("return 1;", "return 43;");

        await Assert.That(opened.Failure).IsNull();
        await Assert.That(edited.Failure).Contains("analyzer が例外");
        await Assert.That(edited.Errors).IsNull();
    }

    /// <summary>抑止器が抑える診断は昇格した警告でも編集を拒まないことの検査</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_diagnostic_the_suppressor_removes_does_not_reject_the_edit()
    {
        var (_, edited) = await ProbeAsync("value + 1", "value + 42");

        await Assert.That(edited.Failure).IsNull();
        await Assert.That(edited.Errors!).IsEmpty();
    }

    /// <summary>文書の本体の中を編集した場合でも compilation の終わりに報告する analyzer の診断を落とさないことの検査</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_compilation_end_diagnostic_caused_by_a_body_edit_rejects_the_edit()
    {
        var (_, edited) = await ProbeAsync("return Helper(value);", "return value;");

        await Assert.That(edited.Failure).IsNull();
        await Assert.That(edited.Errors!.Select(error => error.Id)).IsEquivalentTo(["SV0002"]);
    }

    /// <summary>source を pdb に埋め込む build でも検査器が開いて編集を判定することの検査</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_build_that_embeds_sources_in_the_pdb_is_probed()
    {
        var (opened, edited) = await ProbeAsync(
            "return 1;",
            "return 42;",
            "/debug:portable",
            "/embed"
        );

        await Assert.That(opened.Failure).IsNull();
        await Assert.That(edited.Errors!.Select(error => error.Id)).IsEquivalentTo(["SV0001"]);
    }

    /// <summary>検査器を開いて編集一件を調べた応答</summary>
    /// <param name="find">置き換える text(置き換えの対象は最初の出現)</param>
    /// <param name="replacement">挿入する text</param>
    /// <param name="extra">csc に足す引数</param>
    /// <returns>開く要求と調べる要求の応答</returns>
    private static async Task<(ProbeResponse Opened, ProbeResponse Edited)> ProbeAsync(
        string find,
        string replacement,
        params string[] extra
    )
    {
        var directory = Directory.CreateTempSubdirectory("mutation-probe-analysis-");
        try
        {
            var source = Path.Combine(directory.FullName, "Subject.cs");
            var bytes = Encoding.UTF8.GetBytes(Subject);
            await File.WriteAllBytesAsync(source, bytes).ConfigureAwait(false);
            var analyzer = Path.Combine(directory.FullName, "SampleAnalyzers.dll");
            EmitAnalyzers(analyzer);
            var arguments = CscArguments(directory.FullName, source, analyzer, extra);
            var start = Subject.IndexOf(find, StringComparison.Ordinal);
            var edit = new ProbeEdit(
                source,
                Convert.ToHexStringLower(SHA256.HashData(bytes)),
                start,
                find.Length,
                replacement
            );
            using var input = new StringReader(Requests(directory.FullName, arguments, edit));
            await using var output = new StringWriter();
            await ProbeLoop.RunAsync(input, output, CancellationToken.None).ConfigureAwait(false);
            var responses = output
                .ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line =>
                    JsonSerializer.Deserialize<ProbeResponse>(line, CompilerProbeContract.Json)!
                )
                .ToArray();
            return (responses[0], responses[1]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>警告を error に昇格し検査用の analyzer を読み込む csc の引数</summary>
    /// <param name="directory">build の作業 directory</param>
    /// <param name="source">対象の source の path</param>
    /// <param name="analyzer">検査用の analyzer の assembly の path</param>
    /// <param name="extra">csc に足す引数</param>
    /// <returns>csc に渡す引数の列</returns>
    private static string[] CscArguments(
        string directory,
        string source,
        string analyzer,
        string[] extra
    ) =>
        [
            "/target:library",
            "/warnaserror+",
            "/deterministic+",
            $"/out:{Path.Combine(directory, "obj", "Sample.dll")}",
            $"/analyzer:{analyzer}",
            .. extra,
            .. Platform("System.Runtime.dll", "System.Private.CoreLib.dll")
                .Select(reference => $"/reference:{reference}"),
            source,
        ];

    /// <summary>検査器を一つの compilation で開き編集一件を調べる要求の行</summary>
    /// <param name="directory">build の作業 directory</param>
    /// <param name="arguments">csc に渡す引数</param>
    /// <param name="edit">調べる編集</param>
    /// <returns>改行で区切った開く要求と調べる要求</returns>
    private static string Requests(string directory, string[] arguments, ProbeEdit edit) =>
        string.Join(
            '\n',
            JsonSerializer.Serialize(
                new ProbeRequest(
                    Open: new ProbeSetup(
                        [
                            new ProbeCompilation(
                                Path.Combine(directory, "Sample.csproj"),
                                arguments,
                                null,
                                Required: true
                            ),
                        ],
                        0,
                        directory,
                        []
                    )
                ),
                CompilerProbeContract.Json
            ),
            JsonSerializer.Serialize(
                new ProbeRequest(Check: new ProbeCheck(edit, Path.Combine(directory, "emitted"))),
                CompilerProbeContract.Json
            )
        );
}
