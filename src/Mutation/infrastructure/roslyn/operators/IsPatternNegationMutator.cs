using Mutation.Infrastructure.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>is 式の根の pattern を not で包み、根が not なら外す変異の生成</summary>
public sealed class IsPatternNegationMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (
            GetIsPattern(node) is not { } expression
            || node.ContainsDirectives
            || MutationContexts.HasExpressionHazard(expression)
        )
        {
            return [];
        }

        var replacement = Reverse(expression, (CSharpParseOptions)model.SyntaxTree.Options);
        if (replacement is null || !InPlaceBinding.IsValid(model, node, replacement))
        {
            return [];
        }

        return
        [
            new MutationCandidate.ExpressionSwap(
                (ExpressionSyntax)node,
                _ => replacement,
                nameof(IsPatternNegationMutator),
                replacement.NormalizeWhitespace().ToString(),
                MutationContexts.IsStaticContext(node)
            ),
        ];
    }

    /// <summary>is 型構文も含む根の pattern の取り出し</summary>
    private static IsPatternExpressionSyntax? GetIsPattern(SyntaxNode node) =>
        node switch
        {
            IsPatternExpressionSyntax expression => expression,
            BinaryExpressionSyntax { Right: TypeSyntax type } expression when expression.IsKind(SyntaxKind.IsExpression) =>
                SyntaxFactory.IsPatternExpression(expression.Left, expression.OperatorToken, SyntaxFactory.TypePattern(type)),
            _ => null,
        };

    /// <summary>根の pattern の反転</summary>
    private static ExpressionSyntax? Reverse(IsPatternExpressionSyntax expression, CSharpParseOptions options)
    {
        if (expression.Pattern is UnaryPatternSyntax negated)
        {
            var positive = expression.WithPattern(negated.Pattern.WithTriviaFrom(negated));
            // is に直接続く型名は is 型構文として解析されるため単体 source と同じ形への再解析
            return SyntaxFactory.ParseExpression(positive.ToFullString(), options: options);
        }

        if (options.LanguageVersion < LanguageVersion.CSharp9)
        {
            return null;
        }

        var keyword = expression.IsKeyword;
        if (keyword.TrailingTrivia.Count == 0)
        {
            keyword = keyword.WithTrailingTrivia(SyntaxFactory.Space);
        }

        return expression.WithIsKeyword(keyword).WithPattern(Negate(expression.Pattern));
    }

    /// <summary>pattern の not による否定。and と or は not より弱く結合するため括弧で包む形</summary>
    private static UnaryPatternSyntax Negate(PatternSyntax pattern)
    {
        var operand = pattern.WithoutTrivia();
        return SyntaxFactory
            .UnaryPattern(
                SyntaxFactory.Token(SyntaxKind.NotKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                operand is BinaryPatternSyntax ? SyntaxFactory.ParenthesizedPattern(operand) : operand
            )
            .WithTriviaFrom(pattern);
    }
}
