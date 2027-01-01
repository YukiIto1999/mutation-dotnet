using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>checked 式を外して桁あふれの検査を外側の文脈へ戻す変異の生成</summary>
public sealed class CheckedMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        // 外側も checked なら外しても同じ検査が残るため対象外
        // 検査対象の演算がなければ挙動が変わらないため対象外
        if (
            node is not CheckedExpressionSyntax expression
            || !expression.IsKind(SyntaxKind.CheckedExpression)
            || expression.ContainsDirectives
            || OuterContextIsChecked(expression, model)
            || !ChecksAnyOperation(expression, model)
        )
        {
            return [];
        }

        return
        [
            new MutationCandidate.ExpressionSwap(
                expression,
                visited => Unwrap((CheckedExpressionSyntax)visited),
                nameof(CheckedMutator),
                Unwrap(expression).NormalizeWhitespace().ToString(),
                MutationContexts.IsStaticContext(expression)
            ),
        ];
    }

    /// <summary>checked を外した後に効く文脈が桁あふれを検査するかの判定</summary>
    private static bool OuterContextIsChecked(
        CheckedExpressionSyntax expression,
        SemanticModel model
    ) =>
        expression
            .Ancestors()
            .FirstOrDefault(node =>
                node is CheckedExpressionSyntax or CheckedStatementSyntax
            ) switch
        {
            CheckedExpressionSyntax outer => outer.IsKind(SyntaxKind.CheckedExpression),
            CheckedStatementSyntax block => block.IsKind(SyntaxKind.CheckedStatement),
            _ => model.Compilation.Options.CheckOverflow,
        };

    /// <summary>checked の内側に実行時に桁あふれを検査する演算があるかの判定</summary>
    private static bool ChecksAnyOperation(
        CheckedExpressionSyntax expression,
        SemanticModel model
    ) =>
        model.GetOperation(expression.Expression) is { } operation
        && operation
            .DescendantsAndSelf()
            .Any(child =>
                IsOverflowChecked(child)
                && child
                    .Syntax.AncestorsAndSelf()
                    .FirstOrDefault(node =>
                        node is CheckedExpressionSyntax or CheckedStatementSyntax
                    ) == expression
            );

    /// <summary>定数畳み込みされずに桁あふれを検査する演算かの判定</summary>
    private static bool IsOverflowChecked(IOperation operation) =>
        !operation.ConstantValue.HasValue
        && operation switch
        {
            IBinaryOperation binary => binary.IsChecked,
            IUnaryOperation unary => unary.IsChecked,
            IConversionOperation conversion => conversion.IsChecked,
            IIncrementOrDecrementOperation step => step.IsChecked,
            ICompoundAssignmentOperation compound => compound.IsChecked,
            _ => false,
        };

    /// <summary>
    /// checked を外した式
    /// 一次式でなければ括弧で包んで文字列化しても結合を保つ形
    /// </summary>
    private static ExpressionSyntax Unwrap(CheckedExpressionSyntax expression)
    {
        var inner = expression.Expression;
        var primary =
            inner
            is ParenthesizedExpressionSyntax
                or IdentifierNameSyntax
                or LiteralExpressionSyntax
                or InvocationExpressionSyntax
                or MemberAccessExpressionSyntax
                or ElementAccessExpressionSyntax;
        return primary
            ? inner.WithTriviaFrom(expression)
            : SyntaxFactory
                .ParenthesizedExpression(inner.WithoutTrivia())
                .WithTriviaFrom(expression);
    }
}
