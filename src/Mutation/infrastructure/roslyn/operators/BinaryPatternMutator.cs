using Mutation.Infrastructure.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>pattern の and と or を入れ替える変異の生成</summary>
public sealed class BinaryPatternMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (
            node is not BinaryPatternSyntax pattern
            || pattern.ContainsDirectives
            || PatternSites.Context(pattern) is not { } context
        )
        {
            return [];
        }

        // 式の置換単位は三項演算子で包むため、変数を宣言する pattern を含めば対象外
        if (context is ExpressionSyntax expression && MutationContexts.HasExpressionHazard(expression))
        {
            return [];
        }

        var patternIndex = PatternSites.IndexOf(context, pattern);
        var replacementKind = pattern.IsKind(SyntaxKind.OrPattern) ? SyntaxKind.AndPattern : SyntaxKind.OrPattern;
        var replacement = Swap(pattern, replacementKind);

        // 不成立や網羅性の破れを式単体の投機的束縛では検出できないため元の位置での検査
        if (patternIndex < 0 || !InPlaceBinding.IsValid(model, pattern, replacement))
        {
            return [];
        }

        var candidate = PatternSites.Candidate(
            context,
            visited => PatternSites.Rewrite<BinaryPatternSyntax>(
                visited,
                patternIndex,
                current => Swap(current, replacementKind)
            ),
            nameof(BinaryPatternMutator),
            replacement.NormalizeWhitespace().ToString(),
            pattern
        );
        return candidate is null ? [] : [candidate];
    }

    /// <summary>結合子を替えた pattern。元の木の結合を文字列化と再解析の後も保つよう括弧を補う形</summary>
    private static PatternSyntax Swap(BinaryPatternSyntax pattern, SyntaxKind replacementKind)
    {
        var keyword = replacementKind == SyntaxKind.AndPattern ? SyntaxKind.AndKeyword : SyntaxKind.OrKeyword;
        var operatorToken = SyntaxFactory.Token(
            pattern.OperatorToken.LeadingTrivia,
            keyword,
            pattern.OperatorToken.TrailingTrivia
        );
        var andOperands = replacementKind == SyntaxKind.AndPattern;
        var swapped = SyntaxFactory.BinaryPattern(
            replacementKind,
            andOperands && pattern.Left.IsKind(SyntaxKind.OrPattern) ? Parenthesize(pattern.Left) : pattern.Left,
            operatorToken,
            andOperands && pattern.Right is BinaryPatternSyntax ? Parenthesize(pattern.Right) : pattern.Right
        );
        return NeedsParentheses(pattern, replacementKind) ? Parenthesize(swapped) : swapped;
    }

    /// <summary>結合子を替えた pattern が親の結合から外れるかの判定</summary>
    /// <remarks>and の operand になる or と、同じ結合子の右 operand は、括弧がなければ再解析で別の木になる</remarks>
    private static bool NeedsParentheses(BinaryPatternSyntax pattern, SyntaxKind replacementKind)
    {
        if (pattern.Parent is not BinaryPatternSyntax parent)
        {
            return false;
        }

        var looserThanParent = parent.IsKind(SyntaxKind.AndPattern) && replacementKind == SyntaxKind.OrPattern;
        var sameRightOperand = parent.Right == pattern && parent.IsKind(replacementKind);
        return looserThanParent || sameRightOperand;
    }

    /// <summary>trivia を外側へ移した括弧付きの pattern</summary>
    private static ParenthesizedPatternSyntax Parenthesize(PatternSyntax pattern) =>
        SyntaxFactory.ParenthesizedPattern(pattern.WithoutTrivia()).WithTriviaFrom(pattern);
}
