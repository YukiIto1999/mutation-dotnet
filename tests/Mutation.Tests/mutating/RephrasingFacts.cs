using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>build が拒否する編集に代える別の書き方の編集の検査</summary>
public sealed class RephrasingFacts
{
    /// <summary>呼び出しの順を記録する Log と引数 x を使える検査対象の method の本体</summary>
    /// <returns>
    /// 本体
    /// 別の書き方を持つ変異の数
    /// </returns>
    public static IEnumerable<(string Body, int Rephrased)> Bodies() =>
        [
            ("{ if (x > 1) { Log(1); } else { Log(2); } Log(3); return x; }", 5),
            ("{ if (x > 1) return 1; Log(3); return 2; }", 3),
            (
                "{ if (x > 1) { Log(1); return 1; } else if (x > 0) { Log(2); return 2; } return 3; }",
                5
            ),
            ("{ if (x > 1) { Log(1); return 1; } else { return 2; } }", 3),
            (
                "{ if (x > 0) { if (x > 1) { throw new InvalidOperationException(); } } return x; }",
                6
            ),
            ("{ if (x > 0) { if (x > 1) return 1; else return 2; } Log(3); return x; }", 5),
            ("{ while (x > 0) { Log(x); x--; } return x; }", 2),
            ("{ for (var i = 0; i < x; i++) { Log(i); Log(x); } return x; }", 3),
            ("{ for (; x > 0; x--) { Log(x); } return x; }", 3),
            // 一度も回らない繰り返しごと取り除けるのは見出しが作用を持たない for だけ
            ("{ for (var i = x; i > 0; i--) { Log(i); } return x; }", 3),
            ("{ for (var i = Math.Abs(x); i > 0; i--) { Log(i); } return x; }", 2),
            (
                "{ switch (x) { case 0: if (x == 0) { Log(1); return 5; } Log(2); break; default: Log(3); break; } return x; }",
                3
            ),
            (
                "{ if (x > 0) return Twice(x); Log(1); return 0; int Twice(int n) { Log(n); return n * 2; } }",
                4
            ),
            ("{ if (x > 2) if (x > 3) Log(1); else Log(2); return x; }", 7),
            ("{ if (x > 0) { var y = x; Log(y); } { var y = 2; Log(y); } return x; }", 3),
            (
                "{ if (x > 0) { int.TryParse(\"4\", out var held); Log(held); } Log(held); return x; }",
                3
            ),
            // 取り除く範囲にラベルかディレクティブがあれば別の書き方の作成なし
            ("{ if (x > 1) return 1; if (x > 0) goto end; Log(1); end: return 2; }", 3),
            ("{\n#if DEBUG\n Log(1);\n#endif\n Log(2); return x; }", 0),
        ];

    /// <summary>戻り値のないメソッドの早期脱出は処理を一つも残さない本体で書けること</summary>
    [Test]
    public async Task A_void_early_exit_can_be_written_as_an_empty_body()
    {
        const string source =
            "public class C { public static void Run() { throw new System.Exception(); } }";
        var candidate = Snippet
            .Collect(source)
            .Single(c => c.OperatorName == "MethodBodyNullifier");
        var patch = SourceEdits.Rephrase(candidate, out _);
        await Assert.That(patch).IsNotNull();
        var edited = source[..patch!.Start] + patch.Text + source[patch.End..];
        await Assert.That(edited).DoesNotContain("throw");
        await Assert.That(edited).DoesNotContain("return");
        await Assert
            .That(
                Snippet
                    .Parse(edited)
                    .Model.Compilation.GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
            )
            .IsEmpty();
    }

    /// <summary>別の書き方が演算子の編集と同じ振る舞いをし到達しないコードを残さないこと</summary>
    /// <param name="body">変異させる method の本体</param>
    /// <param name="expected">別の書き方を持つ変異の数</param>
    /// <returns>変異ごとに両方を実行する非同期検査</returns>
    [Test]
    [MethodDataSource(nameof(Bodies))]
    public async Task A_rephrased_edit_behaves_like_the_operator_edit_without_unreachable_code(
        string body,
        int expected
    )
    {
        var source = Program(body);
        var rephrased = 0;
        foreach (var (candidate, primary, other) in Rephrased(source, body))
        {
            rephrased++;
            var name = $"{candidate.OperatorName} {candidate.Target} -> {other}";
            await Assert.That(Outcomes(other)).IsEqualTo(Outcomes(primary)).Because(name);
            await Assert.That(Unreachable(other)).IsEmpty().Because(name);
        }

        await Assert.That(rephrased).IsEqualTo(expected);
    }

    /// <summary>本体の候補のうち別の書き方を持つものについて両方の編集を当てた文書の列挙</summary>
    private static IEnumerable<(
        MutationCandidate Candidate,
        SyntaxTree Primary,
        SyntaxTree Rephrased
    )> Rephrased(string source, string body)
    {
        var (tree, model) = Snippet.Parse(source);
        var start = source.IndexOf(body, StringComparison.Ordinal);
        foreach (
            var candidate in CandidateCollector.Collect(
                tree.GetRoot(),
                model,
                CandidateCollector.DefaultOperators,
                MutationPolicy.Everything
            )
        )
        {
            var edit = candidate.Origin ?? candidate;
            if (
                edit.Target.SpanStart >= start
                && SourceEdits.Rephrase(edit, out var other) is not null
            )
            {
                _ = SourceEdits.Render(edit, out var primary);
                yield return (edit, primary!, other!);
            }
        }
    }

    /// <summary>本体を持つ method を引数ごとの戻り値か例外と記録の列として実行する program</summary>
    private static string Program(string body) =>
        $$"""
            using System;
            public static class Sample
            {
                private static readonly int held = 9;
                private static string log = "";
                private static void Log(int n) => log += n + ",";
                public static string Run(int x)
                {
                    log = "";
                    try { return M(x) + ":" + log; }
                    catch (InvalidOperationException e) { return e.GetType().Name + ":" + log; }
                }
                private static int M(int x) {{body}}
            }
            """;

    /// <summary>引数 0 から 4 までの実行の結果</summary>
    private static string Outcomes(SyntaxTree tree) =>
        Snippet.Inspect(
            Snippet.Parse(tree.ToString()).Model.Compilation,
            assembly =>
            {
                var run = assembly.GetType("Sample")!.GetMethod("Run")!;
                return string.Join('|', Enumerable.Range(0, 5).Select(x => run.Invoke(null, [x])));
            }
        );

    /// <summary>到達しないコードの警告</summary>
    private static IEnumerable<Diagnostic> Unreachable(SyntaxTree tree) =>
        Snippet
            .Parse(tree.ToString())
            .Model.Compilation.WithOptions(
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            )
            .GetDiagnostics()
            .Where(diagnostic => diagnostic.Id == "CS0162");
}
