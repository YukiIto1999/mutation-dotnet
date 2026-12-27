using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>ジャンプ文一件の除去による実行結果の差の検査</summary>
public sealed class StatementRemoverFacts
{
    /// <summary>文ごとの除去で観測する制御フローの断片</summary>
    private const string Source = """
        public static class C
        {
            public static int Jump()
            {
                int sum = 0;
                foreach (var x in new[] { 3, 0, 8 })
                {
                    if (x >= 0)
                        if (x == 0) break;
                        else sum += x;
                }
                return sum;
            }

            private static System.Collections.Generic.IEnumerable<int> Stream(int x)
            {
                yield return x;
                yield break;
            }

            private static System.Collections.Generic.IEnumerable<int> MaybeStream(bool stop)
            {
                if (stop) yield break;
                yield return 19;
            }

            public static int Count() => System.Linq.Enumerable.Count(Stream(19));
            public static int CountAfterStop() => System.Linq.Enumerable.Count(MaybeStream(true));

            private static int Guard(bool rejected, int x)
            {
                if (rejected) throw new System.InvalidOperationException();
                return x;
            }

            public static int Guarded()
            {
                try { return Guard(true, 8); }
                catch (System.InvalidOperationException) { return -1; }
            }

            public static int Skip()
            {
                int sum = 0;
                for (var i = 0; i < 4; i++)
                {
                    if (i == 1) continue;
                    sum += i;
                }
                return sum;
            }

            private static int counter;

            private static void Bump(bool stop)
            {
                if (stop) return;
                counter++;
            }

            public static int Bumped()
            {
                counter = 0;
                Bump(true);
                return counter;
            }
        }
        """;

    /// <summary>単体編集と schemata で同じジャンプ文だけを除去した場合の結果</summary>
    /// <param name="original">除去する元の文</param>
    /// <param name="before">編集の位置を特定する元のテキスト</param>
    /// <param name="after">同じ位置に残すテキスト</param>
    /// <param name="witness">差を観測する公開メソッド名</param>
    /// <param name="baseline">除去が無効な場合の結果</param>
    /// <param name="mutated">除去した場合の結果</param>
    [Test]
    [Arguments("break;", "if (x == 0) break;", "if (x == 0) {}", "Jump", 3, 11)]
    [Arguments("yield return x;", "        yield return x;\n", "", "Count", 1, 0)]
    [Arguments("yield break;", "if (stop) yield break;", "if (stop) {}", "CountAfterStop", 0, 1)]
    [Arguments(
        "throw new System.InvalidOperationException();",
        "throw new System.InvalidOperationException();",
        "{}",
        "Guarded",
        -1,
        8
    )]
    [Arguments("continue;", "if (i == 1) continue;", "if (i == 1) {}", "Skip", 5, 6)]
    [Arguments("return;", "if (stop) return;", "if (stop) {}", "Bumped", 0, 1)]
    public async Task A_single_jump_omission_changes_only_its_path(
        string original,
        string before,
        string after,
        string witness,
        int baseline,
        int mutated
    )
    {
        var (tree, model) = Snippet.Parse(Source);
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything
        );
        var (id, candidate) = candidates
            .Select((candidate, id) => (id, candidate))
            .Single(pair =>
                pair.candidate.OperatorName == nameof(StatementRemover)
                && pair.candidate.Target.ToString() == original
            );
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var edited = Source[..patch.Start] + patch.Text + Source[patch.End..];
        await Assert
            .That(edited)
            .IsEqualTo(Source.Replace(before, after, StringComparison.Ordinal));
        await Assert
            .That(Snippet.Inspect(model.Compilation, item => Run(item, witness)))
            .IsEqualTo(baseline);
        await Assert
            .That(
                Snippet.Inspect(Snippet.Parse(edited).Model.Compilation, item => Run(item, witness))
            )
            .IsEqualTo(mutated);

        var (assembly, _) = Snippet.EmitWithSchemata(Source);
        await Assert.That(Run(assembly, witness)).IsEqualTo(baseline);
        assembly
            .GetType("MutationInjected.MutantSwitch")!
            .GetMethod("Activate")!
            .Invoke(null, [id, long.MaxValue]);
        await Assert.That(Run(assembly, witness)).IsEqualTo(mutated);
    }

    /// <summary>do の末尾の return は、落とすと条件を再評価して繰り返し得る場合だけ取り除くこと</summary>
    [Test]
    public async Task Only_a_repeating_do_loop_has_work_after_its_final_return()
    {
        const string source =
            "class C { void Once() { do { return; } while (1 > 2); } void Repeat(int n) { do { return; } while (--n > 0); } }";
        var candidate = Snippet
            .Collect(source)
            .Single(c => c.OperatorName == nameof(StatementRemover));
        await Assert
            .That(candidate.ReportTarget.SpanStart)
            .IsEqualTo(source.LastIndexOf("return;", StringComparison.Ordinal));
    }

    /// <summary>制御フローを壊すか観測可能な継続がない文の除去の抑止</summary>
    /// <param name="source">対象を含むコンパイル可能な型本体</param>
    /// <param name="original">除去してはならない元の文</param>
    [Test]
    [Arguments(
        "int M(int x) { switch (x) { case 0: break; default: return x; } return 2; }",
        "break;"
    )]
    [Arguments(
        "int M(bool b) { while (true) { switch (b) { case true: if (b) break; return 1; } return 2; } }",
        "break;"
    )]
    [Arguments(
        "int M(bool b) { if (b) return 1; throw new System.Exception(); }",
        "throw new System.Exception();"
    )]
    [Arguments(
        "void M(out int x) { throw new System.Exception(); }",
        "throw new System.Exception();"
    )]
    [Arguments(
        "int M() { System.Func<int> f = () => { throw new System.Exception(); }; return f(); }",
        "throw new System.Exception();"
    )]
    [Arguments(
        "void M() { if (false) throw new System.Exception(); }",
        "throw new System.Exception();"
    )]
    [Arguments("int M() { return 1; }", "return 1;")]
    [Arguments(
        "string M(string s) => s ?? throw new System.Exception();",
        "throw new System.Exception()"
    )]
    [Arguments(
        "System.Collections.Generic.IEnumerable<int> M() { yield return 1; }",
        "yield return 1;"
    )]
    [Arguments(
        "System.Collections.Generic.IEnumerable<int> M() { yield return 1; yield break; }",
        "yield break;"
    )]
    [Arguments(
        "System.Collections.Generic.IEnumerable<int> M(bool b) { yield return 1; if (b) yield break; }",
        "yield break;"
    )]
    [Arguments(
        "System.Collections.Generic.IEnumerable<int> M(bool b) { yield return 1; if (b) yield break; static System.Collections.Generic.IEnumerable<int> Other() { yield return 2; } }",
        "yield break;"
    )]
    [Arguments(
        "System.Collections.Generic.IEnumerable<int> M(bool b) { yield return 1; if (b) yield break; if (false) yield return 2; }",
        "yield break;"
    )]
    [Arguments(
        "System.Collections.Generic.IEnumerable<int> M() { int value; yield return value = 1; yield return value; }",
        "yield return value = 1;"
    )]
    [Arguments("void M() { Log(); return; } static void Log() { }", "return;")]
    [Arguments("void M(bool b) { if (b) { Log(); return; } } static void Log() { }", "return;")]
    [Arguments("void M(bool b) { if (b) return; else Log(); } static void Log() { }", "return;")]
    [Arguments(
        "void M(bool b) { try { if (b) { Log(); return; } } finally { Log(); } } static void Log() { }",
        "return;"
    )]
    [Arguments("void M(bool b) { if (b) return; return; }", "return;")]
    [Arguments(
        "void M() { System.Action a = () => { Log(); return; }; a(); } static void Log() { }",
        "return;"
    )]
    [Arguments(
        "void M(int x) { switch (x) { case 0: return; default: Log(); break; } } static void Log() { }",
        "return;"
    )]
    [Arguments(
        "void M(bool b) { int v; if (b) v = 1; else return; Log(v); } static void Log(int v) { }",
        "return;"
    )]
    [Arguments(
        "void M(int[] xs) { foreach (var x in xs) { Log(); continue; } } static void Log() { }",
        "continue;"
    )]
    [Arguments(
        "void M(int[] xs) { foreach (var x in xs) { if (x > 0) { Log(); continue; } } } static void Log() { }",
        "continue;"
    )]
    [Arguments(
        "void M(int n) { do { Log(); continue; } while (--n > 0); } static void Log() { }",
        "continue;"
    )]
    [Arguments(
        "int M(int[] xs) { int v; foreach (var x in xs) { if (x > 0) v = x; else continue; return v; } return 0; }",
        "continue;"
    )]
    public async Task Invalid_or_no_op_omissions_are_not_candidates(string source, string original)
    {
        var (tree, model) = Snippet.Parse($"class C {{ {source} }}");
        var sourceOnly = new List<MutationCandidate>();
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything,
            sourceOnly
        );
        await Assert
            .That(
                candidates
                    .Concat(sourceOnly)
                    .Any(c =>
                        c.OperatorName == nameof(StatementRemover)
                        && c.Target.ToString() == original
                    )
            )
            .IsFalse();
    }

    /// <summary>後続の最上位ステートメントで使う変数の確定代入の保持</summary>
    [Test]
    public async Task Throw_omission_cannot_unassign_a_later_top_level_read()
    {
        var candidates = await TopLevelCandidates(
            """
            int value;
            if (args.Length == 0) throw new System.Exception();
            else value = 8;
            return value;
            """
        );
        await Assert
            .That(
                candidates.Any(c =>
                    c.OperatorName == nameof(StatementRemover)
                    && c.Target.ToString() == "throw new System.Exception();"
                )
            )
            .IsFalse();
    }

    /// <summary>最上位ステートメントの return は後続の文を飛ばす場合に限る除去</summary>
    /// <param name="source">最上位ステートメントのプログラム</param>
    /// <param name="removable">return の除去候補を作るべきか</param>
    [Test]
    [Arguments("if (args.Length == 0) return;\nSystem.Console.WriteLine();", true)]
    [Arguments(
        "System.Console.WriteLine();\nif (args.Length == 0) return;\nstatic void Local() { }",
        false
    )]
    public async Task A_top_level_return_is_removed_only_before_a_later_statement(
        string source,
        bool removable
    )
    {
        var candidates = await TopLevelCandidates(source);
        await Assert
            .That(
                candidates.Any(c =>
                    c.OperatorName == nameof(StatementRemover) && c.Target.ToString() == "return;"
                )
            )
            .IsEqualTo(removable);
    }

    /// <summary>最上位ステートメントの実行形式から集めた高速経路と単体ソース経路の候補</summary>
    /// <param name="source">最上位ステートメントのプログラム</param>
    /// <returns>既定の演算子による全候補</returns>
    private static async Task<IReadOnlyList<MutationCandidate>> TopLevelCandidates(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var options = new CSharpCompilationOptions(OutputKind.ConsoleApplication);
        var compilation = CSharpCompilation.Create(
            "TopLevelJump",
            [tree],
            Snippet.References,
            options
        );
        var sourceOnly = new List<MutationCandidate>();
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            compilation.GetSemanticModel(tree),
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything,
            sourceOnly
        );
        return [.. candidates, .. sourceOnly];
    }

    /// <summary>対象メソッドを実行した結果の観測</summary>
    /// <param name="assembly">対照か変異後の assembly</param>
    /// <param name="method">クラス C の公開 static メソッド名</param>
    /// <returns>ジャンプ文の有無を観測する整数の結果</returns>
    private static int Run(Assembly assembly, string method) =>
        (int)assembly.GetType("C")!.GetMethod(method)!.Invoke(null, [])!;
}
