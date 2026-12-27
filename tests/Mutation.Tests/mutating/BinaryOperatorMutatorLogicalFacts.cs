using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>排他的論理和の反転と論理・ビット演算子の交換での被演算子の結合の検査</summary>
public sealed class BinaryOperatorMutatorLogicalFacts
{
    /// <summary>排他的論理和の型に応じた反転候補の生成</summary>
    /// <param name="type">排他的論理和の値の型</param>
    /// <param name="inversion">型に応じた反転の表示</param>
    [Test]
    [Arguments("bool", "a() == b()")]
    [Arguments("int", "~(a() ^ b())")]
    [Arguments("int?", "~(a() ^ b())")]
    public async Task Xor_inverts_once_per_operand_and_retains_the_and_swap(
        string type,
        string inversion
    )
    {
        var candidates = Snippet
            .Collect(
                $"class C {{ {type} Combine(System.Func<{type}> a, System.Func<{type}> b) => a() ^ b(); }}"
            )
            .Where(c => c.OperatorName == nameof(BinaryOperatorMutator))
            .ToArray();

        await Assert
            .That(candidates.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["a() & b()", inversion]);
        await Assert.That(candidates.All(CandidatePatch.ReparsesIdentically)).IsTrue();
    }

    /// <summary>真偽値の排他的論理和の両被演算子の結合の維持</summary>
    [Test]
    public async Task Boolean_xor_equality_preserves_both_operand_groups()
    {
        const string source =
            "class C { bool Combine(bool a, bool b, bool c, bool d) => a & b ^ c == d; }";
        var (tree, model) = Snippet.Parse(source);
        var xor = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<BinaryExpressionSyntax>()
            .Single(node => node.IsKind(SyntaxKind.ExclusiveOrExpression));
        var candidate = new BinaryOperatorMutator()
            .Candidates(xor, model)
            .Single(c => c.ReplacementText == "(a & b) == (c == d)");
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var mutated = source[..patch.Start] + patch.Text + source[patch.End..];

        await Assert
            .That(mutated)
            .IsEqualTo(
                "class C { bool Combine(bool a, bool b, bool c, bool d) => (a & b) == (c == d); }"
            );
    }

    /// <summary>強い演算子への交換での被演算子の結合の維持と単体編集の導出</summary>
    /// <param name="body">変異元の式</param>
    /// <param name="replacement">外側の演算子を交換した式の表示</param>
    [Test]
    [Arguments("a || b || c", "(a || b) && c")]
    [Arguments("a | b & c", "a & (b & c)")]
    public async Task Stronger_swaps_keep_operand_groups_and_render_a_single_edit(
        string body,
        string replacement
    )
    {
        var source = $"class C {{ bool M(bool a, bool b, bool c) => {body}; }}";
        var (tree, model) = Snippet.Parse(source);
        var outer = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single()
            .ExpressionBody!.Expression;
        var candidate = new BinaryOperatorMutator().Candidates(outer, model).Single();
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;

        await Assert.That(candidate.ReplacementText).IsEqualTo(replacement);
        await Assert.That(CandidatePatch.ReparsesIdentically(candidate)).IsTrue();
        await Assert
            .That(source[..patch.Start] + patch.Text + source[patch.End..])
            .IsEqualTo(source.Replace(body, replacement, StringComparison.Ordinal));
    }
}
