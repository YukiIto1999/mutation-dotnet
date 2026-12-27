using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>二項演算子を同系統の別演算子へ置き換える変異の生成</summary>
public sealed partial class BinaryOperatorMutator : IMutationOperator
{
    /// <summary>二項演算子から入れ替え先の列への対応</summary>
    private static readonly Dictionary<SyntaxKind, SyntaxKind[]> Swaps = new()
    {
        [SyntaxKind.AddExpression] = [SyntaxKind.SubtractExpression],
        [SyntaxKind.SubtractExpression] = [SyntaxKind.AddExpression],
        [SyntaxKind.MultiplyExpression] = [SyntaxKind.DivideExpression],
        [SyntaxKind.DivideExpression] = [SyntaxKind.MultiplyExpression],
        [SyntaxKind.ModuloExpression] = [SyntaxKind.MultiplyExpression],
        [SyntaxKind.LessThanExpression] =
        [
            SyntaxKind.LessThanOrEqualExpression,
            SyntaxKind.GreaterThanOrEqualExpression,
            SyntaxKind.GreaterThanExpression,
        ],
        [SyntaxKind.LessThanOrEqualExpression] =
        [
            SyntaxKind.LessThanExpression,
            SyntaxKind.GreaterThanExpression,
        ],
        [SyntaxKind.GreaterThanExpression] =
        [
            SyntaxKind.GreaterThanOrEqualExpression,
            SyntaxKind.LessThanOrEqualExpression,
            SyntaxKind.LessThanExpression,
        ],
        [SyntaxKind.GreaterThanOrEqualExpression] =
        [
            SyntaxKind.GreaterThanExpression,
            SyntaxKind.LessThanExpression,
        ],
        [SyntaxKind.EqualsExpression] = [SyntaxKind.NotEqualsExpression],
        [SyntaxKind.NotEqualsExpression] = [SyntaxKind.EqualsExpression],
        [SyntaxKind.LogicalAndExpression] = [SyntaxKind.LogicalOrExpression],
        [SyntaxKind.LogicalOrExpression] = [SyntaxKind.LogicalAndExpression],
        [SyntaxKind.BitwiseAndExpression] = [SyntaxKind.BitwiseOrExpression],
        [SyntaxKind.BitwiseOrExpression] = [SyntaxKind.BitwiseAndExpression],
        [SyntaxKind.ExclusiveOrExpression] = [SyntaxKind.BitwiseAndExpression],
        [SyntaxKind.LeftShiftExpression] =
        [
            SyntaxKind.RightShiftExpression,
            SyntaxKind.UnsignedRightShiftExpression,
        ],
        [SyntaxKind.RightShiftExpression] =
        [
            SyntaxKind.LeftShiftExpression,
            SyntaxKind.UnsignedRightShiftExpression,
        ],
        [SyntaxKind.UnsignedRightShiftExpression] =
        [
            SyntaxKind.LeftShiftExpression,
            SyntaxKind.RightShiftExpression,
        ],
    };

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (
            node is not BinaryExpressionSyntax binary
            || !Swaps.TryGetValue(binary.Kind(), out var replacements)
            || !OperandsAllowed(binary, model, out var left, out var right)
        )
        {
            yield break;
        }

        var builtIn = HasBuiltInBinding(binary, model, left, right);
        var checkInPlace = !builtIn || NeedsConstantBindingCheck(binary, model);
        var inStatic = MutationContexts.IsStaticContext(binary);
        foreach (var replacementKind in replacements)
        {
            if (!SupportsShiftSwap(binary, replacementKind, builtIn ? left : null))
            {
                continue;
            }

            var replacement = Rebuild(binary, replacementKind);
            string? sourceOnlyReason = null;
            if (
                checkInPlace
                && !InPlaceBinding.TryBindExpression(
                    model,
                    binary,
                    replacement,
                    out sourceOnlyReason
                )
            )
            {
                continue;
            }

            yield return CreateCandidate(
                binary,
                replacementKind,
                replacement,
                inStatic,
                sourceOnlyReason
            );
        }

        if (InvertedXor(binary, model, inStatic) is { } inverted)
        {
            yield return inverted;
        }
    }

    private static bool HasBuiltInBinding(
        BinaryExpressionSyntax binary,
        SemanticModel model,
        ITypeSymbol? left,
        ITypeSymbol? right
    ) =>
        model.GetSymbolInfo(binary).Symbol
            is IMethodSymbol { MethodKind: MethodKind.BuiltinOperator }
        && (
            binary.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression
            || (HasPredefinedOperandType(left) && HasPredefinedOperandType(right))
        );

    private static MutationCandidate.ExpressionSwap? InvertedXor(
        BinaryExpressionSyntax binary,
        SemanticModel model,
        bool inStatic
    )
    {
        if (
            !binary.IsKind(SyntaxKind.ExclusiveOrExpression)
            || XorInversion(binary, model) is not { } inversion
        )
        {
            return null;
        }
        var replacement = Rebuild(binary, inversion.Kind);
        string? sourceOnlyReason = null;
        return
            (inversion.TypeInvariant && !model.GetConstantValue(binary).HasValue)
            || InPlaceBinding.TryBindExpression(model, binary, replacement, out sourceOnlyReason)
            ? CreateCandidate(binary, inversion.Kind, replacement, inStatic, sourceOnlyReason)
            : null;
    }

    /// <summary>演算子だけを変更する候補の生成</summary>
    /// <param name="binary">元の二項式</param>
    /// <param name="replacementKind">置換先の構文 kind</param>
    /// <param name="replacement">報告用の置換後の式</param>
    /// <param name="inStatic">静的初期化文脈の有無</param>
    /// <param name="sourceOnlyReason">単体ソースでのみ置換できる場合の理由</param>
    /// <returns>被演算子を一度ずつ含む候補</returns>
    private static MutationCandidate.ExpressionSwap CreateCandidate(
        BinaryExpressionSyntax binary,
        SyntaxKind replacementKind,
        ExpressionSyntax replacement,
        bool inStatic,
        string? sourceOnlyReason
    ) =>
        new(
            binary,
            visited => Rebuild(visited, replacementKind),
            nameof(BinaryOperatorMutator),
            replacement.NormalizeWhitespace().ToString(),
            inStatic
        )
        {
            SourceOnlyReason = sourceOnlyReason,
        };

    /// <summary>被演算子を保った二項式の置換</summary>
    /// <param name="visited">訪問済みの元の式</param>
    /// <param name="replacementKind">置換先の構文 kind</param>
    /// <returns>演算子を置き換えた式</returns>
    private static ExpressionSyntax Rebuild(ExpressionSyntax visited, SyntaxKind replacementKind)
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
    /// <remarks>左結合の演算子なので、左は置換後より弱い二項式、右は置換後より強くない二項式を括弧で保護</remarks>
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

    /// <summary>二項演算子の優先順位。大きいほど強く結び付き、null 合体を最も弱い 0 とする</summary>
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
