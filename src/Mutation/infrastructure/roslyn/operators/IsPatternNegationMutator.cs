using Mutation.Infrastructure.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>is 式の根の pattern を not で包み、根が not なら外す変異の生成</summary>
public sealed class IsPatternNegationMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (node is not ExpressionSyntax expression || node.ContainsDirectives)
        {
            return [];
        }

        var replacement = NegatedExpression(expression, model);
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

    /// <summary>型名としても解析できる定数名の束縛を保つ根の否定</summary>
    /// <param name="expression">元の構文木に属する式</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <returns>反転する式か対象外を示す不在</returns>
    private static ExpressionSyntax? NegatedExpression(ExpressionSyntax expression, SemanticModel model)
    {
        if (expression is IsPatternExpressionSyntax pattern)
        {
            return MutationContexts.HasExpressionHazard(pattern) ? null : Reverse(pattern, (CSharpParseOptions)model.SyntaxTree.Options);
        }
        if (expression is not BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression, Right: TypeSyntax type } binary
            || MutationContexts.HasExpressionHazard(binary))
        {
            return null;
        }

        return model.GetOperation(binary) is IIsPatternOperation { Pattern: IConstantPatternOperation }
            ? SyntaxFactory.PrefixUnaryExpression(SyntaxKind.LogicalNotExpression,
                SyntaxFactory.ParenthesizedExpression(binary.WithoutTrivia())).WithTriviaFrom(binary)
            : Reverse(SyntaxFactory.IsPatternExpression(binary.Left, binary.OperatorToken, SyntaxFactory.TypePattern(type)), (CSharpParseOptions)model.SyntaxTree.Options);
    }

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
