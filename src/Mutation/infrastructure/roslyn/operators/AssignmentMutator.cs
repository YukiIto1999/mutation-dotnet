using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>代入演算子の変更による書き込みの変異候補の生成</summary>
public sealed class AssignmentMutator : IMutationOperator
{
    /// <summary>代入演算子から入れ替え先への対応</summary>
    private static readonly Dictionary<SyntaxKind, SyntaxKind[]> Swaps = new()
    {
        [SyntaxKind.AddAssignmentExpression] = [SyntaxKind.SubtractAssignmentExpression],
        [SyntaxKind.SubtractAssignmentExpression] = [SyntaxKind.AddAssignmentExpression],
        [SyntaxKind.MultiplyAssignmentExpression] = [SyntaxKind.DivideAssignmentExpression],
        [SyntaxKind.DivideAssignmentExpression] = [SyntaxKind.MultiplyAssignmentExpression],
        [SyntaxKind.ModuloAssignmentExpression] = [SyntaxKind.MultiplyAssignmentExpression],
        [SyntaxKind.CoalesceAssignmentExpression] = [SyntaxKind.SimpleAssignmentExpression],
        [SyntaxKind.LeftShiftAssignmentExpression] =
        [
            SyntaxKind.RightShiftAssignmentExpression,
            SyntaxKind.UnsignedRightShiftAssignmentExpression,
        ],
        [SyntaxKind.RightShiftAssignmentExpression] =
        [
            SyntaxKind.LeftShiftAssignmentExpression,
            SyntaxKind.UnsignedRightShiftAssignmentExpression,
        ],
        [SyntaxKind.UnsignedRightShiftAssignmentExpression] =
        [
            SyntaxKind.LeftShiftAssignmentExpression,
            SyntaxKind.RightShiftAssignmentExpression,
        ],
        [SyntaxKind.AndAssignmentExpression] =
        [
            SyntaxKind.OrAssignmentExpression,
            SyntaxKind.ExclusiveOrAssignmentExpression,
        ],
        [SyntaxKind.OrAssignmentExpression] =
        [
            SyntaxKind.AndAssignmentExpression,
            SyntaxKind.ExclusiveOrAssignmentExpression,
        ],
        [SyntaxKind.ExclusiveOrAssignmentExpression] =
        [
            SyntaxKind.AndAssignmentExpression,
            SyntaxKind.OrAssignmentExpression,
        ],
    };

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (
            node is not AssignmentExpressionSyntax assignment
            || !Swaps.TryGetValue(assignment.Kind(), out var replacements)
            || !OperandsAllowed(assignment, model, out var left, out var right)
        )
        {
            yield break;
        }

        var builtIn =
            BinaryOperatorMutator.HasPredefinedOperandType(left)
            && BinaryOperatorMutator.HasPredefinedOperandType(right)
            && model.GetOperation(assignment)
                is ICompoundAssignmentOperation { OperatorMethod: null };
        var rightShiftsAreEquivalent =
            builtIn && BinaryOperatorMutator.RightShiftsAreEquivalent(left);
        var inStatic = MutationContexts.IsStaticContext(assignment);
        foreach (var kind in replacements)
        {
            if (!SupportsShiftSwap(assignment, kind, rightShiftsAreEquivalent))
            {
                continue;
            }

            var replacement = RebuildExpression(assignment, kind);
            string? sourceOnlyReason = null;
            if (
                !builtIn
                && !InPlaceBinding.TryBindExpression(
                    model,
                    assignment,
                    replacement,
                    out sourceOnlyReason
                )
            )
            {
                continue;
            }

            yield return new MutationCandidate.ExpressionSwap(
                assignment,
                visited => RebuildExpression(visited, kind),
                nameof(AssignmentMutator),
                replacement.NormalizeWhitespace().ToString(),
                inStatic
            )
            {
                SourceOnlyReason = sourceOnlyReason,
            };
        }
    }

    /// <summary>訪問済みの代入式の、演算子だけを替えた再構築</summary>
    /// <param name="visited">訪問済みの元の代入式</param>
    /// <param name="kind">代入の置換先の構文 kind</param>
    /// <returns>代入先も値も複製しない式</returns>
    private static AssignmentExpressionSyntax RebuildExpression(
        ExpressionSyntax visited,
        SyntaxKind kind
    )
    {
        var current = (AssignmentExpressionSyntax)visited;
        return SyntaxFactory.AssignmentExpression(kind, current.Left, current.Right);
    }

    /// <summary>代入先が静的に演算子交換を許すかの判定</summary>
    /// <param name="assignment">元の代入式</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <param name="left">型が解決できた代入先の型</param>
    /// <param name="right">右辺の暗黙変換前の型</param>
    /// <returns>静的に束縛できる対象なら真</returns>
    private static bool OperandsAllowed(
        AssignmentExpressionSyntax assignment,
        SemanticModel model,
        out ITypeSymbol? left,
        out ITypeSymbol? right
    )
    {
        left = model.GetTypeInfo(assignment.Left).Type;
        right = model.GetTypeInfo(assignment.Right).Type;
        if (model.GetSymbolInfo(assignment.Left).Symbol is IEventSymbol)
        {
            return false;
        }

        if (
            left is null
            || left.TypeKind
                is TypeKind.Dynamic
                    or TypeKind.Pointer
                    or TypeKind.FunctionPointer
                    or TypeKind.Error
            || right?.TypeKind is TypeKind.Dynamic or TypeKind.Error
        )
        {
            return false;
        }

        return assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)
            || (
                left.SpecialType != SpecialType.System_String && left.TypeKind != TypeKind.Delegate
            );
    }

    /// <summary>対象の言語版で区別可能なシフトへの置換</summary>
    /// <param name="assignment">元の代入式</param>
    /// <param name="replacementKind">代入の置換先の構文 kind</param>
    /// <param name="rightShiftsAreEquivalent">組み込み右シフトの符号拡張が同じか</param>
    /// <returns>組み込みの等価な右シフトを重複させない置換なら真</returns>
    private static bool SupportsShiftSwap(
        AssignmentExpressionSyntax assignment,
        SyntaxKind replacementKind,
        bool rightShiftsAreEquivalent
    ) =>
        replacementKind switch
        {
            SyntaxKind.UnsignedRightShiftAssignmentExpression => !rightShiftsAreEquivalent
                && ((CSharpParseOptions)assignment.SyntaxTree.Options).LanguageVersion
                    >= LanguageVersion.CSharp11,
            SyntaxKind.RightShiftAssignmentExpression => !rightShiftsAreEquivalent
                || !assignment.IsKind(SyntaxKind.UnsignedRightShiftAssignmentExpression),
            _ => true,
        };
}
