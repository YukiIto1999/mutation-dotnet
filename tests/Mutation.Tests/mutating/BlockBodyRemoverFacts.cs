using System.Reflection;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>for・foreach・catch の複数文の本体だけを空にする変異の検査</summary>
public sealed class BlockBodyRemoverFacts
{
    /// <summary>本体の有無を戻り値で観測するループと例外処理</summary>
    private const string Source = """
        public static class C
        {
            public static int Sum()
            {
                int total = 0;
                foreach (var x in new[] { 1, 2 })
                {
                    total += x;
                    total++;
                }
                return total;
            }

            public static int Doubling()
            {
                int total = 0;
                for (var i = 0; i < 3; i++)
                {
                    total += i;
                    total *= 2;
                }
                return total;
            }

            public static int Recover()
            {
                int code = 1;
                try { throw new System.InvalidOperationException(); }
                catch (System.InvalidOperationException)
                {
                    code = 7;
                    code++;
                }
                return code;
            }
        }
        """;

    /// <summary>単体編集と schemata で同じ本体だけを空にした場合の結果</summary>
    /// <param name="witness">本体を含み差を観測する公開メソッド名</param>
    /// <param name="baseline">変異が無効な場合の結果</param>
    /// <param name="mutated">本体を空にした場合の結果</param>
    [Test]
    [Arguments("Sum", 5, 0)]
    [Arguments("Doubling", 8, 0)]
    [Arguments("Recover", 8, 1)]
    public async Task Emptying_a_compound_body_skips_only_that_body(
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
                pair.candidate.OperatorName == nameof(BlockBodyRemover)
                && Method(pair.candidate) == witness
            );
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var edited = Source[..patch.Start] + patch.Text + Source[patch.End..];
        await Assert.That(candidate.ReplacementText).IsEqualTo("{}");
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

    /// <summary>終わらないループになりやすい本体・単独の文・compile できない編集・未到達の本体・iterator の本体の除外</summary>
    /// <param name="member">対象外の本体を含むメソッド</param>
    [Test]
    [Arguments("void M(bool b) { while (b) { Log(); b = Next(); } }")]
    [Arguments("void M(bool b) { do { Log(); b = Next(); } while (b); }")]
    [Arguments("void M() { for (;;) { Log(); if (Next()) break; } }")]
    [Arguments("void M(int n) { for (var i = 0; true; i++) { Log(); if (i > n) break; } }")]
    [Arguments("void M(int n) { for (var i = 0; i < n;) { Log(); i++; } }")]
    [Arguments("void M(int[] xs) { foreach (var x in xs) { Log(); } }")]
    [Arguments("void M(int[] xs) { foreach (var x in xs) { Log(); ; } }")]
    [Arguments(
        "System.Collections.Generic.IEnumerable<int> M(int[] xs) { foreach (var x in xs) { Log(); yield return x; } }"
    )]
    [Arguments("int M() { try { return F(); } catch (System.Exception) { Log(); return -1; } }")]
    [Arguments(
        "int M() { int v; try { v = F(); } catch (System.Exception) { Log(); v = 0; } return v; }"
    )]
    [Arguments("void M(int[] xs) { return; foreach (var x in xs) { Log(); Log(); } }")]
    [Arguments("void M(int[] xs) { foreach (var x in xs) {\n#if DEBUG\nLog();\n#endif\nLog(); } }")]
    public async Task Unsafe_single_or_uncompilable_bodies_are_not_emptied(string member)
    {
        var (tree, model) = Snippet.Parse(
            "class C { static void Log() { } static bool Next() => false; static int F() => 1; "
                + member
                + " }"
        );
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
                candidates.Concat(sourceOnly).Any(c => c.OperatorName == nameof(BlockBodyRemover))
            )
            .IsFalse();
    }

    /// <summary>候補を含むメソッドの名前</summary>
    private static string Method(MutationCandidate candidate) =>
        candidate.Target.Ancestors().OfType<MethodDeclarationSyntax>().First().Identifier.ValueText;

    /// <summary>対象メソッドを実行した結果の観測</summary>
    /// <param name="assembly">対照か変異後の assembly</param>
    /// <param name="method">クラス C の公開 static メソッド名</param>
    /// <returns>本体の有無を観測する整数の結果</returns>
    private static int Run(Assembly assembly, string method) =>
        (int)assembly.GetType("C")!.GetMethod(method)!.Invoke(null, [])!;
}
