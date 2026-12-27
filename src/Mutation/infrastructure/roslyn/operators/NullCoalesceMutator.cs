using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>null 合体演算子の片側削除と優先順位の逆転</summary>
public sealed class NullCoalesceMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (
            node
            is not BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } coalesce
        )
        {
            yield break;
        }

        var inStatic = MutationContexts.IsStaticContext(coalesce);
        var left = model.GetTypeInfo(coalesce.Left).Type;
        if (coalesce.Right is not ThrowExpressionSyntax)
        {
            yield return new MutationCandidate.ExpressionSwap(
                coalesce,
                visited => ((BinaryExpressionSyntax)visited).Right,
                nameof(NullCoalesceMutator),
                coalesce.Right.NormalizeWhitespace().ToString(),
                inStatic
            );
        }

        if (
            left is not null
            && (
                left.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T
                || SymbolEqualityComparer.Default.Equals(left, model.GetTypeInfo(coalesce).Type)
            )
        )
        {
            yield return new MutationCandidate.ExpressionSwap(
                coalesce,
                visited => ((BinaryExpressionSyntax)visited).Left,
                nameof(NullCoalesceMutator),
                coalesce.Left.NormalizeWhitespace().ToString(),
                inStatic
            );
        }

        if (
            left is null or { TypeKind: TypeKind.Error or TypeKind.Dynamic }
            || coalesce.Right is ThrowExpressionSyntax
        )
        {
            yield break;
        }

        var right = model.GetTypeInfo(coalesce.Right);
        if (
            right.Nullability.FlowState != NullableFlowState.MaybeNull
            || !SymbolEqualityComparer.Default.Equals(left, right.Type)
            || SameOperand(coalesce.Left, coalesce.Right)
        )
        {
            yield break;
        }

        yield return new MutationCandidate.ExpressionSwap(
            coalesce,
            Reverse,
            nameof(NullCoalesceMutator),
            Reverse(coalesce).NormalizeWhitespace().ToString(),
            inStatic
        );
    }

    /// <summary>逆転しても元のソースのままになるオペランドの一致</summary>
    private static bool SameOperand(ExpressionSyntax left, ExpressionSyntax right)
    {
        if (left.ContainsDirectives || right.ContainsDirectives || left.RawKind != right.RawKind)
        {
            return false;
        }
        if (left is IdentifierNameSyntax first && right is IdentifierNameSyntax second)
        {
            return first.Identifier.ValueText == second.Identifier.ValueText;
        }

        var length = left.Span.Length;
        if (length != right.Span.Length)
        {
            return false;
        }
        // 呼び出し側引数式には空白も含まれ得るため正規化した構文での比較は不可
        var text = left.SyntaxTree.GetText();
        var a = left.SpanStart;
        var b = right.SpanStart;
        for (var i = 0; i < length; i++)
        {
            if (text[a + i] != text[b + i])
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>右結合の入れ子を左辺として括った優先順位の逆転</summary>
    private static BinaryExpressionSyntax Reverse(ExpressionSyntax expression)
    {
        var node = (BinaryExpressionSyntax)expression;
        var first = node.Right.IsKind(SyntaxKind.CoalesceExpression)
            ? SyntaxFactory.ParenthesizedExpression(node.Right)
            : node.Right;
        return node.WithLeft(first).WithRight(node.Left);
    }
}
