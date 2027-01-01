using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>被演算子と元の結合を保ったまま演算子だけを替えた二項式の組み立て</summary>
internal static class BinaryExpressionRebuilder
{
    /// <summary>被演算子を保った二項式の置換</summary>
    /// <param name="visited">訪問済みの元の式</param>
    /// <param name="replacementKind">置換先の構文 kind</param>
    /// <returns>演算子を置き換えた式</returns>
    internal static ExpressionSyntax Rebuild(ExpressionSyntax visited, SyntaxKind replacementKind)
    {
        var current = (BinaryExpressionSyntax)visited;
        if (replacementKind == SyntaxKind.BitwiseNotExpression)
        {
            return SyntaxFactory
                .PrefixUnaryExpression(
                    SyntaxKind.BitwiseNotExpression,
                    SyntaxFactory.ParenthesizedExpression(current.WithoutTrivia())
                )
                .WithTriviaFrom(current);
        }

        if (
            replacementKind == SyntaxKind.EqualsExpression
            && current.IsKind(SyntaxKind.ExclusiveOrExpression)
        )
        {
            return SyntaxFactory.BinaryExpression(
                replacementKind,
                EqualityOperand(current.Left, right: false),
                EqualityOperand(current.Right, right: true)
            );
        }

        return SyntaxFactory.BinaryExpression(
            replacementKind,
            Grouped(current.Left, replacementKind, right: false),
            Grouped(current.Right, replacementKind, right: true)
        );
    }

    /// <summary>置換後の演算子の下で元の結合を保つ被演算子</summary>
    /// <remarks>
    /// 左結合の演算子なので左は置換後より弱い二項式を括弧で保護
    /// 右は置換後より強くない二項式を括弧で保護
    /// </remarks>
    /// <param name="operand">元の二項式の被演算子</param>
    /// <param name="replacementKind">置換先の構文 kind</param>
    /// <param name="right">置換後の二項式の右側か</param>
    /// <returns>置換後も元と同じ構文木の位置に収まる被演算子</returns>
    private static ExpressionSyntax Grouped(
        ExpressionSyntax operand,
        SyntaxKind replacementKind,
        bool right
    ) =>
        operand is BinaryExpressionSyntax inner
        && (
            Precedence(inner.Kind()) < Precedence(replacementKind)
            || (right && Precedence(inner.Kind()) == Precedence(replacementKind))
        )
            ? SyntaxFactory.ParenthesizedExpression(operand.WithoutTrivia()).WithTriviaFrom(operand)
            : operand;

    /// <summary>
    /// 二項演算子の優先順位
    /// 大きいほど強く結び付き null 合体の優先順位は最も弱い 0
    /// </summary>
    private static int Precedence(SyntaxKind kind) =>
        kind switch
        {
            SyntaxKind.MultiplyExpression
            or SyntaxKind.DivideExpression
            or SyntaxKind.ModuloExpression => 10,
            SyntaxKind.AddExpression or SyntaxKind.SubtractExpression => 9,
            SyntaxKind.LeftShiftExpression
            or SyntaxKind.RightShiftExpression
            or SyntaxKind.UnsignedRightShiftExpression => 8,
            SyntaxKind.LessThanExpression
            or SyntaxKind.LessThanOrEqualExpression
            or SyntaxKind.GreaterThanExpression
            or SyntaxKind.GreaterThanOrEqualExpression
            or SyntaxKind.IsExpression
            or SyntaxKind.AsExpression => 7,
            SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression => 6,
            SyntaxKind.BitwiseAndExpression => 5,
            SyntaxKind.ExclusiveOrExpression => 4,
            SyntaxKind.BitwiseOrExpression => 3,
            SyntaxKind.LogicalAndExpression => 2,
            SyntaxKind.LogicalOrExpression => 1,
            _ => 0,
        };

    /// <summary>排他的論理和を等価比較に替えたときの被演算子の結合の維持</summary>
    /// <param name="operand">元の排他的論理和の被演算子</param>
    /// <param name="right">置換後の等価比較の右側か</param>
    /// <returns>等価比較より先に評価する必要がある部分を括弧で保護した被演算子</returns>
    private static ExpressionSyntax EqualityOperand(ExpressionSyntax operand, bool right) =>
        operand.Kind() is SyntaxKind.BitwiseAndExpression or SyntaxKind.ExclusiveOrExpression
        || (
            right && operand.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression
        )
            ? SyntaxFactory.ParenthesizedExpression(operand.WithoutTrivia()).WithTriviaFrom(operand)
            : operand;
}
