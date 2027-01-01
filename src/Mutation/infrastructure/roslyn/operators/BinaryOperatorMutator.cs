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

            var replacement = BinaryExpressionRebuilder.Rebuild(binary, replacementKind);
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

    /// <summary>組み込みの演算子に束縛されるという条件と等価比較か被演算子が組み込み型という条件を満たす二項式かの判定</summary>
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

    /// <summary>排他的論理和を等価比較かビット反転に替える候補(反転先が無いか束縛できなければ不在)</summary>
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
        var replacement = BinaryExpressionRebuilder.Rebuild(binary, inversion.Kind);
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
            visited => BinaryExpressionRebuilder.Rebuild(visited, replacementKind),
            nameof(BinaryOperatorMutator),
            replacement.NormalizeWhitespace().ToString(),
            inStatic
        )
        {
            SourceOnlyReason = sourceOnlyReason,
        };
}
