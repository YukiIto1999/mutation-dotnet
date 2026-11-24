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
    [Arguments("throw new System.InvalidOperationException();", "throw new System.InvalidOperationException();", "{}", "Guarded", -1, 8)]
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
            .Single(pair => pair.candidate.OperatorName == nameof(StatementRemover) && pair.candidate.Target.ToString() == original);
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate, tree)).Patch;
        var edited = Source[..patch.Start] + patch.Text + Source[patch.End..];
        await Assert.That(edited).IsEqualTo(Source.Replace(before, after, StringComparison.Ordinal));
        await Assert.That(Snippet.Inspect(model.Compilation, item => Run(item, witness))).IsEqualTo(baseline);
        await Assert.That(Snippet.Inspect(Snippet.Parse(edited).Model.Compilation, item => Run(item, witness))).IsEqualTo(mutated);

        var (assembly, _) = Snippet.EmitWithSchemata(Source);
        await Assert.That(Run(assembly, witness)).IsEqualTo(baseline);
        assembly.GetType("MutationInjected.MutantSwitch")!.GetMethod("Activate")!.Invoke(null, [id, long.MaxValue]);
        await Assert.That(Run(assembly, witness)).IsEqualTo(mutated);
    }

    /// <summary>制御フローを壊すか観測可能な継続がない文の除去の抑止</summary>
    /// <param name="source">対象を含むコンパイル可能な型本体</param>
    /// <param name="original">除去してはならない元の文</param>
    [Test]
    [Arguments("int M(int x) { switch (x) { case 0: break; default: return x; } return 2; }", "break;")]
    [Arguments("int M(bool b) { while (true) { switch (b) { case true: if (b) break; return 1; } return 2; } }", "break;")]
    [Arguments("int M(bool b) { if (b) return 1; throw new System.Exception(); }", "throw new System.Exception();")]
    [Arguments("void M(out int x) { throw new System.Exception(); }", "throw new System.Exception();")]
    [Arguments("int M() { System.Func<int> f = () => { throw new System.Exception(); }; return f(); }", "throw new System.Exception();")]
    [Arguments("void M() { if (false) throw new System.Exception(); }", "throw new System.Exception();")]
    [Arguments("int M() { return 1; }", "return 1;")]
    [Arguments("string M(string s) => s ?? throw new System.Exception();", "throw new System.Exception()")]
    [Arguments("System.Collections.Generic.IEnumerable<int> M() { yield return 1; }", "yield return 1;")]
    [Arguments("System.Collections.Generic.IEnumerable<int> M() { yield return 1; yield break; }", "yield break;")]
    [Arguments("System.Collections.Generic.IEnumerable<int> M(bool b) { yield return 1; if (b) yield break; }", "yield break;")]
    [Arguments("System.Collections.Generic.IEnumerable<int> M(bool b) { yield return 1; if (b) yield break; static System.Collections.Generic.IEnumerable<int> Other() { yield return 2; } }", "yield break;")]
    [Arguments("System.Collections.Generic.IEnumerable<int> M(bool b) { yield return 1; if (b) yield break; if (false) yield return 2; }", "yield break;")]
    [Arguments("System.Collections.Generic.IEnumerable<int> M() { int value; yield return value = 1; yield return value; }", "yield return value = 1;")]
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
        await Assert.That(candidates.Concat(sourceOnly).Any(c =>
            c.OperatorName == nameof(StatementRemover) && c.Target.ToString() == original
        )).IsFalse();
    }

    /// <summary>後続の最上位ステートメントで使う変数の確定代入の保持</summary>
    [Test]
    public async Task Throw_omission_cannot_unassign_a_later_top_level_read()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            int value;
            if (args.Length == 0) throw new System.Exception();
            else value = 8;
            return value;
            """);
        var compilation = CSharpCompilation.Create(
            "TopLevelJump",
            [tree],
            Snippet.References,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication)
        );
        var sourceOnly = new List<MutationCandidate>();
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            compilation.GetSemanticModel(tree),
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything,
            sourceOnly
        );
        await Assert.That(candidates.Concat(sourceOnly).Any(c =>
            c.OperatorName == nameof(StatementRemover) && c.Target.ToString() == "throw new System.Exception();"
        )).IsFalse();
    }

    /// <summary>対象メソッドを実行した結果の観測</summary>
    /// <param name="assembly">対照か変異後の assembly</param>
    /// <param name="method">クラス C の公開 static メソッド名</param>
    /// <returns>ジャンプ文の有無を観測する整数の結果</returns>
    private static int Run(Assembly assembly, string method) => (int)assembly.GetType("C")!.GetMethod(method)!.Invoke(null, [])!;
}
