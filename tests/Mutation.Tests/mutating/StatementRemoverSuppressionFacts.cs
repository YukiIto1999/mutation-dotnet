using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>制御フローを壊すか観測できる継続のない文の除去を候補にしない検査</summary>
public sealed class StatementRemoverSuppressionFacts
{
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
}
