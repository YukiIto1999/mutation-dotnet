using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>二項演算子変異の生成条件の検査</summary>
public sealed class BinaryOperatorMutatorFacts
{
    /// <summary>整数の加算に対する減算への交換の生成</summary>
    [Test]
    public async Task Integer_addition_yields_a_subtraction_swap()
    {
        var candidates = Snippet.Collect("class C { int M(int a, int b) => a + b; }");
        var swaps = candidates.Where(c => c.OperatorName == "BinaryOperatorMutator").ToArray();
        await Assert.That(swaps.Length).IsEqualTo(1);
        await Assert.That(swaps[0].ReplacementText).IsEqualTo("a - b");
    }

    /// <summary>実行時に演算子が決まる加算を静的な交換の対象にしないこと</summary>
    [Test]
    public async Task Dynamic_addition_has_no_statically_bound_swap()
    {
        var (tree, model) = Snippet.Parse("class C { dynamic Sum(int a, dynamic b) => a + b; }");
        var sum = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<BinaryExpressionSyntax>()
            .Single();
        await Assert.That(new BinaryOperatorMutator().Candidates(sum, model)).IsEmpty();
    }

    /// <summary>文字列連結に対する算術交換の抑止</summary>
    [Test]
    public async Task String_concatenation_yields_no_arithmetic_swap()
    {
        var candidates = Snippet.Collect("class C { string M(string a, string b) => a + b; }");
        await Assert
            .That(candidates.Count(c => c.OperatorName == "BinaryOperatorMutator"))
            .IsEqualTo(0);
    }

    /// <summary>厳密比較の境界と逆方向の置換候補の集合</summary>
    /// <param name="original">変異元の比較演算子</param>
    /// <param name="first">境界を含む比較候補の一つ目</param>
    /// <param name="second">比較候補の二つ目</param>
    /// <param name="third">比較候補の三つ目</param>
    [Test]
    [Arguments("<", "<=", ">", ">=")]
    [Arguments(">", "<", "<=", ">=")]
    public async Task Strict_comparisons_keep_the_boundary_and_both_reversals(
        string original,
        string first,
        string second,
        string third
    )
    {
        var texts = Snippet
            .Collect($"class C {{ bool M(int a, int b) => a {original} b; }}")
            .Where(c => c.OperatorName == nameof(BinaryOperatorMutator))
            .Select(c => c.ReplacementText)
            .ToArray();
        await Assert.That(texts.Length).IsEqualTo(3);
        await Assert.That(texts).IsEquivalentTo([$"a {first} b", $"a {second} b", $"a {third} b"]);
    }

    /// <summary>相方の演算子が定義されない型に対する交換の抑止</summary>
    [Test]
    public async Task User_defined_subtraction_without_addition_yields_no_swap()
    {
        var source = """
            using System;
            class C { TimeSpan M(DateTime a, DateTime b) => a - b; }
            """;
        var candidates = Snippet.Collect(source);
        await Assert
            .That(candidates.Count(c => c.OperatorName == "BinaryOperatorMutator"))
            .IsEqualTo(0);
    }

    /// <summary>null 許容整数の比較に対する交換の生成</summary>
    [Test]
    public async Task Lifted_nullable_comparison_still_yields_swaps()
    {
        var candidates = Snippet.Collect("class C { bool M(int? a, int? b) => a == b; }");
        await Assert
            .That(candidates.Count(c => c.OperatorName == "BinaryOperatorMutator"))
            .IsEqualTo(1);
    }

    /// <summary>比較結果が呼び出し側の型に収まる候補だけの生成</summary>
    [Test]
    public async Task Comparisons_with_incompatible_overload_results_are_not_generated()
    {
        const string source = """
            class C
            {
                public static bool operator <(C a, C b) => true;
                public static bool operator >(C a, C b) => false;
                public static C operator <=(C a, C b) => a;
                public static C operator >=(C a, C b) => b;
                bool Compare(C a, C b) => a < b;
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var comparison = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "Compare")
            .ExpressionBody!.Expression;
        var candidate = new BinaryOperatorMutator().Candidates(comparison, model).Single();
        var rendered = (SourceRendering.Rendered)SourceEdits.Render(candidate);
        var patch = rendered.Patch;
        var mutated = source[..patch.Start] + patch.Text + source[patch.End..];

        await Assert
            .That(mutated)
            .IsEqualTo(source.Replace("=> a < b;", "=> a > b;", StringComparison.Ordinal));
        var rebound = CSharpSyntaxTree.ParseText(mutated);
        var replacement = (await rebound.GetRootAsync())
            .DescendantNodes()
            .OfType<BinaryExpressionSyntax>()
            .Single();
        var reboundModel = model
            .Compilation.ReplaceSyntaxTree(tree, rebound)
            .GetSemanticModel(rebound);
        await Assert
            .That(reboundModel.GetSymbolInfo(replacement).Symbol?.MetadataName)
            .IsEqualTo("op_GreaterThan");
        await Assert
            .That(
                reboundModel
                    .GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .ToArray()
            )
            .IsEmpty();
    }
}
