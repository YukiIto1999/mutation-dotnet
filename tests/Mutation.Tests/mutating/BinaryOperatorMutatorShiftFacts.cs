using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>シフト演算子の置換候補と言語版・符号に応じた排除の検査</summary>
public sealed class BinaryOperatorMutatorShiftFacts
{
    /// <summary>符号付きシフトの残り二方向の置換候補の集合</summary>
    /// <param name="original">変異元のシフト演算子</param>
    /// <param name="first">一つ目のシフト候補</param>
    /// <param name="second">二つ目のシフト候補</param>
    [Test]
    [Arguments("<<", ">>", ">>>")]
    [Arguments(">>", "<<", ">>>")]
    [Arguments(">>>", "<<", ">>")]
    public async Task Signed_shifts_generate_both_other_directions(
        string original,
        string first,
        string second
    )
    {
        var candidates = Snippet
            .Collect($"class C {{ int Shift(int a, int b) => a {original} b; }}")
            .Where(c => c.OperatorName == nameof(BinaryOperatorMutator))
            .ToArray();

        await Assert.That(candidates.Length).IsEqualTo(2);
        await Assert
            .That(candidates.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo([$"a {first} b", $"a {second} b"]);
        await Assert.That(candidates.All(CandidatePatch.ReparsesIdentically)).IsTrue();
    }

    /// <summary>符号なしの入力に対する等価な右シフト候補の排除</summary>
    /// <param name="type">右シフトする符号なしの値の型</param>
    [Test]
    [Arguments("uint")]
    [Arguments("byte")]
    public async Task Unsigned_inputs_do_not_duplicate_right_shift_behavior(string type)
    {
        var candidates = Snippet
            .Collect(
                $"class C {{ uint Left(uint a, int b) => a << b; int Right({type} a, int b) => (int)(a >> b); }}"
            )
            .Where(c => c.OperatorName == nameof(BinaryOperatorMutator))
            .ToArray();

        await Assert
            .That(candidates.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["a >> b", "a << b"]);
    }

    /// <summary>符号なし右シフトを導入できない言語版の継承</summary>
    [Test]
    public async Task Unsigned_shift_is_not_inserted_in_csharp_ten()
    {
        const string source = "class C { int Shift(int a, int b) => a >> b; }";
        var (tree, model) = Snippet.Parse(source);
        var oldTree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.CSharp10)
        );
        var oldModel = model.Compilation.ReplaceSyntaxTree(tree, oldTree).GetSemanticModel(oldTree);
        var shift = (await oldTree.GetRootAsync())
            .DescendantNodes()
            .OfType<BinaryExpressionSyntax>()
            .Single();

        await Assert
            .That(new BinaryOperatorMutator().Candidates(shift, oldModel).Single().ReplacementText)
            .IsEqualTo("a << b");
    }
}
