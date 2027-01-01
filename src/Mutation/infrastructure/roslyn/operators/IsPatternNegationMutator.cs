using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>is 式の根の pattern を not で包み根が not なら外す変異の生成</summary>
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
    private static ExpressionSyntax? NegatedExpression(
        ExpressionSyntax expression,
        SemanticModel model
    )
    {
        if (expression is IsPatternExpressionSyntax pattern)
        {
            return Reverse(pattern, (CSharpParseOptions)model.SyntaxTree.Options);
        }
        if (
            expression
            is not BinaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.IsExpression,
                Right: TypeSyntax type
            } binary
        )
        {
            return null;
        }

        return
            model.GetOperation(binary) is IIsPatternOperation { Pattern: IConstantPatternOperation }
            ? SyntaxFactory
                .PrefixUnaryExpression(
                    SyntaxKind.LogicalNotExpression,
                    SyntaxFactory.ParenthesizedExpression(binary.WithoutTrivia())
                )
                .WithTriviaFrom(binary)
            : Reverse(
                SyntaxFactory.IsPatternExpression(
                    binary.Left,
                    binary.OperatorToken,
                    SyntaxFactory.TypePattern(type)
                ),
                (CSharpParseOptions)model.SyntaxTree.Options
            );
    }

    /// <summary>根の pattern の反転</summary>
    /// <remarks>
    /// 型名と定数の参照は同じ綴り
    /// 解析器が is に直接続く型名を is 型構文にし not に続く修飾名を定数 pattern にする解析
    /// 組み立てた構文木はこの解析と形が分かれるため単体 source と同じ形に揃える再解析
    /// </remarks>
    private static ExpressionSyntax? Reverse(
        IsPatternExpressionSyntax expression,
        CSharpParseOptions options
    )
    {
        ExpressionSyntax reversed;
        if (expression.Pattern is UnaryPatternSyntax negated)
        {
            reversed = expression.WithPattern(negated.Pattern.WithTriviaFrom(negated));
        }
        else
        {
            if (options.LanguageVersion < LanguageVersion.CSharp9)
            {
                return null;
            }

            var keyword = expression.IsKeyword;
            if (keyword.TrailingTrivia.Count == 0)
            {
                keyword = keyword.WithTrailingTrivia(SyntaxFactory.Space);
            }

            reversed = expression.WithIsKeyword(keyword).WithPattern(Negate(expression.Pattern));
        }

        return SyntaxFactory.ParseExpression(reversed.ToFullString(), options: options);
    }

    /// <summary>
    /// pattern の not による否定
    /// and と or は not より弱く結合するため括弧で包む形
    /// </summary>
    private static UnaryPatternSyntax Negate(PatternSyntax pattern)
    {
        var operand = pattern.WithoutTrivia();
        return SyntaxFactory
            .UnaryPattern(
                SyntaxFactory.Token(SyntaxKind.NotKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                operand is BinaryPatternSyntax
                    ? SyntaxFactory.ParenthesizedPattern(operand)
                    : operand
            )
            .WithTriviaFrom(pattern);
    }
}
