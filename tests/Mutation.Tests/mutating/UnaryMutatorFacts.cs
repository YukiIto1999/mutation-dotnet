using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>単項演算子の置換候補の検査</summary>
public sealed class UnaryMutatorFacts
{
    /// <summary>被演算子を複製しない単項演算子の置換候補の集合</summary>
    /// <param name="type">単項演算子の値の型</param>
    /// <param name="original">変異元の単項演算子</param>
    /// <param name="expected">期待する置換後の単項式</param>
    [Test]
    [Arguments("int", "-", "+value()")]
    [Arguments("int", "+", "-value()")]
    [Arguments("int?", "-", "+value()")]
    [Arguments("int", "~", "value()")]
    [Arguments("int?", "~", "value()")]
    [Arguments("bool", "!", "value()")]
    public async Task Primitive_unary_operators_yield_the_exact_nonduplicate_replacement(
        string type,
        string original,
        string expected
    )
    {
        var source =
            $"class C {{ {type} Evaluate(System.Func<{type}> value) => {original}value(); }}";
        var candidate = Snippet.Collect(source).Single(c => c.OperatorName == nameof(UnaryMutator));

        await Assert.That(candidate.ReplacementText).IsEqualTo(expected);
        await Assert
            .That(CandidatePatch.Source(candidate))
            .IsEqualTo(source.Replace($"{original}value()", expected, StringComparison.Ordinal));
    }

    /// <summary>overload された単項 plus の呼び出しを落とさない符号置換</summary>
    [Test]
    public async Task User_defined_minus_keeps_distinct_plus_and_operand_only_candidates()
    {
        const string source = """
            class C
            {
                public static C operator -(C value) => value;
                public static C operator +(C value) => new C();
                C Evaluate(C value) => -value;
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var original = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<PrefixUnaryExpressionSyntax>()
            .Single();
        var candidates = new UnaryMutator().Candidates(original, model).ToArray();
        var candidate = candidates.Single(c => c.ReplacementText == "+value");
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var mutated = source[..patch.Start] + patch.Text + source[patch.End..];
        var mutatedTree = CSharpSyntaxTree.ParseText(mutated);
        var mutatedModel = model
            .Compilation.ReplaceSyntaxTree(tree, mutatedTree)
            .GetSemanticModel(mutatedTree);
        var reversed = (await mutatedTree.GetRootAsync())
            .DescendantNodes()
            .OfType<PrefixUnaryExpressionSyntax>()
            .Single();

        await Assert
            .That(candidates.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["+value", "value"]);
        await Assert
            .That(mutated)
            .IsEqualTo(source.Replace("=> -value;", "=> +value;", StringComparison.Ordinal));
        await Assert
            .That(
                (mutatedModel.GetOperation(reversed) as IUnaryOperation)
                    ?.OperatorMethod
                    ?.MetadataName
            )
            .IsEqualTo("op_UnaryPlus");
    }

    /// <summary>数値昇格が選ぶ overload と区別できる単項 minus 除去の維持</summary>
    [Test]
    public async Task Removing_minus_from_a_byte_is_distinct_from_unary_plus_in_overload_resolution()
    {
        const string source = """
            class C
            {
                static int Choose(int value) => 1;
                static int Choose(byte value) => 2;
                int Evaluate(byte value) => Choose(-value);
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var original = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<PrefixUnaryExpressionSyntax>()
            .Single();
        var candidates = new UnaryMutator().Candidates(original, model).ToArray();
        var removal = candidates.Single(c => c.ReplacementText == "value");
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(removal)).Patch;
        var mutated = source[..patch.Start] + patch.Text + source[patch.End..];
        var mutatedTree = CSharpSyntaxTree.ParseText(mutated);
        var mutatedModel = model
            .Compilation.ReplaceSyntaxTree(tree, mutatedTree)
            .GetSemanticModel(mutatedTree);
        var call = (await mutatedTree.GetRootAsync())
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single();
        var method = (IMethodSymbol)mutatedModel.GetSymbolInfo(call).Symbol!;

        await Assert
            .That(candidates.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["+value", "value"]);
        await Assert
            .That(mutated)
            .IsEqualTo(source.Replace("Choose(-value)", "Choose(value)", StringComparison.Ordinal));
        await Assert
            .That(CandidateCollector.SchemataExclusion(removal, model))
            .IsEqualTo("expression-binding");
        await Assert.That(method.Parameters[0].Type.SpecialType).IsEqualTo(SpecialType.System_Byte);
    }

    /// <summary>checked の内側の符号置換を checked overload に束縛すること</summary>
    [Test]
    public async Task Reversing_unary_plus_preserves_the_checked_overload()
    {
        const string source = """
            class C
            {
                public static C operator +(C value) => value;
                public static C operator -(C value) => value;
                public static C operator checked -(C value) => new C();
                C Evaluate(C value) => checked(+value);
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var original = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<PrefixUnaryExpressionSyntax>()
            .Single();
        var candidate = new UnaryMutator().Candidates(original, model).Single();
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var mutated = source[..patch.Start] + patch.Text + source[patch.End..];
        var mutatedTree = CSharpSyntaxTree.ParseText(mutated);
        var mutatedModel = model
            .Compilation.ReplaceSyntaxTree(tree, mutatedTree)
            .GetSemanticModel(mutatedTree);
        var reversed = (await mutatedTree.GetRootAsync())
            .DescendantNodes()
            .OfType<PrefixUnaryExpressionSyntax>()
            .Single();

        await Assert
            .That(mutated)
            .IsEqualTo(
                source.Replace("checked(+value)", "checked(-value)", StringComparison.Ordinal)
            );
        await Assert
            .That(
                (mutatedModel.GetOperation(reversed) as IUnaryOperation)
                    ?.OperatorMethod
                    ?.MetadataName
            )
            .IsEqualTo("op_CheckedUnaryNegation");
    }

    /// <summary>未定義の符号反転と文脈の型に適合しない単項除去の排除</summary>
    /// <param name="members">変異できないメソッドを含む型 member</param>
    [Test]
    [Arguments("ulong Evaluate(ulong value) => +value;")]
    [Arguments(
        "public static bool operator ~(C value) => false; bool Evaluate(C value) => ~value;"
    )]
    [Arguments("string Evaluate(string value) => value!;")]
    [Arguments("public static C operator ++(C value) => value; C Evaluate(C value) => value++;")]
    public async Task Nonapplicable_unary_replacements_are_not_generated(string members)
    {
        var candidates = Snippet.Collect($"class C {{ {members} }}");

        await Assert.That(candidates.Any(c => c.OperatorName == nameof(UnaryMutator))).IsFalse();
    }

    /// <summary>前置と後置の増減候補の維持</summary>
    /// <param name="update">変異元の更新式</param>
    /// <param name="expected">期待する置換後の更新式</param>
    [Test]
    [Arguments("++value", "--value")]
    [Arguments("--value", "++value")]
    [Arguments("value++", "value--")]
    [Arguments("value--", "value++")]
    public async Task Update_operators_keep_their_existing_direction(string update, string expected)
    {
        var candidate = Snippet
            .Collect($"class C {{ int Evaluate(int value) => {update}; }}")
            .Single(c => c.OperatorName == nameof(UnaryMutator));

        await Assert.That(candidate.ReplacementText).IsEqualTo(expected);
    }
}
