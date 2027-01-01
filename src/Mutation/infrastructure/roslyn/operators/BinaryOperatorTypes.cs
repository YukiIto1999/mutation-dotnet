using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn.Operators;

public sealed partial class BinaryOperatorMutator
{
    /// <summary>演算子交換を許す被演算子の確認</summary>
    /// <param name="binary">元の二項式</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <param name="left">null 許容を除いた左被演算子の型</param>
    /// <param name="right">null 許容を除いた右被演算子の型</param>
    /// <returns>演算子交換を許す型の組み合わせなら真</returns>
    private static bool OperandsAllowed(
        BinaryExpressionSyntax binary,
        SemanticModel model,
        out ITypeSymbol? left,
        out ITypeSymbol? right
    )
    {
        var leftType = model.GetTypeInfo(binary.Left);
        var rightType = model.GetTypeInfo(binary.Right);
        left = Unwrap(leftType.Type ?? leftType.ConvertedType);
        right = Unwrap(rightType.Type ?? rightType.ConvertedType);
        if (left is null || right is null || IsExcludedOperand(left) || IsExcludedOperand(right))
        {
            return false;
        }

        if (
            binary.Kind() == SyntaxKind.AddExpression
            && (IsStringOrDelegate(left) || IsStringOrDelegate(right))
        )
        {
            return false;
        }

        return !binary.IsKind(SyntaxKind.SubtractExpression)
            || (!IsDelegate(left) && !IsDelegate(right));
    }

    /// <summary>比較やシフトの変更が定数の束縛へ波及する可能性</summary>
    /// <param name="binary">元の二項式</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>追加の方向で変異する定数式なら真</returns>
    private static bool NeedsConstantBindingCheck(
        BinaryExpressionSyntax binary,
        SemanticModel model
    ) =>
        binary.Kind()
            is SyntaxKind.LessThanExpression
                or SyntaxKind.GreaterThanExpression
                or SyntaxKind.LeftShiftExpression
                or SyntaxKind.RightShiftExpression
                or SyntaxKind.UnsignedRightShiftExpression
        && model.GetConstantValue(binary).HasValue;

    /// <summary>対象の言語版で区別可能なシフトへの置換</summary>
    /// <param name="binary">元の二項式</param>
    /// <param name="replacementKind">置換先の構文 kind</param>
    /// <param name="builtInLeft">組み込みの左被演算子の型(組み込みでなければ不在)</param>
    /// <returns>組み込みの等価な右シフトを重複させない置換なら真</returns>
    private static bool SupportsShiftSwap(
        BinaryExpressionSyntax binary,
        SyntaxKind replacementKind,
        ITypeSymbol? builtInLeft
    ) =>
        replacementKind switch
        {
            SyntaxKind.UnsignedRightShiftExpression => !RightShiftsAreEquivalent(builtInLeft)
                && ((CSharpParseOptions)binary.SyntaxTree.Options).LanguageVersion
                    >= LanguageVersion.CSharp11,
            SyntaxKind.RightShiftExpression => !binary.IsKind(
                SyntaxKind.UnsignedRightShiftExpression
            ) || !RightShiftsAreEquivalent(builtInLeft),
            _ => true,
        };

    /// <summary>組み込みの右シフトで符号拡張が同じになる入力型の判定</summary>
    /// <param name="input">演算に渡す前の左被演算子の型</param>
    /// <returns>左被演算子の値が右シフトで符号拡張されないなら真</returns>
    internal static bool RightShiftsAreEquivalent(ITypeSymbol? input) =>
        Unwrap(input)?.SpecialType
            is SpecialType.System_Byte
                or SpecialType.System_Char
                or SpecialType.System_UInt16
                or SpecialType.System_UInt32
                or SpecialType.System_UInt64
                or SpecialType.System_UIntPtr;

    /// <summary>ユーザー定義の演算子を宣言できない被演算子型の判定</summary>
    /// <param name="operand">暗黙変換を適用する前の型</param>
    /// <returns>組み込み型か列挙型の被演算子なら真</returns>
    internal static bool HasPredefinedOperandType(ITypeSymbol? operand) =>
        Unwrap(operand) is { } type
        && (type.SpecialType != SpecialType.None || type.TypeKind == TypeKind.Enum);

    /// <summary>排他的論理和を同型の論理否定に変異させる構文 kind の選択</summary>
    /// <param name="binary">元の排他的論理和</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>組み込みの反転先と式の型の維持可否(反転先がなければ不在)</returns>
    private static (SyntaxKind Kind, bool TypeInvariant)? XorInversion(
        BinaryExpressionSyntax binary,
        SemanticModel model
    )
    {
        if (model.GetOperation(binary) is not IBinaryOperation { OperatorMethod: null } operation)
        {
            return null;
        }

        return Unwrap(operation.Type)?.SpecialType switch
        {
            SpecialType.System_Boolean
                when IsBooleanOperand(binary.Left, model)
                    && IsBooleanOperand(binary.Right, model) => (
                SyntaxKind.EqualsExpression,
                operation.Type?.SpecialType == SpecialType.System_Boolean
            ),
            SpecialType.System_Int32
            or SpecialType.System_UInt32
            or SpecialType.System_Int64
            or SpecialType.System_UInt64
            or SpecialType.System_IntPtr
            or SpecialType.System_UIntPtr => (SyntaxKind.BitwiseNotExpression, true),
            _ => null,
        };
    }

    /// <summary>値の等価比較として比較できる真偽値被演算子の判定</summary>
    /// <param name="operand">変換前の被演算子</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>暗黙のユーザー定義変換なしで真偽値なら真</returns>
    private static bool IsBooleanOperand(ExpressionSyntax operand, SemanticModel model) =>
        Unwrap(model.GetTypeInfo(operand).Type)?.SpecialType == SpecialType.System_Boolean;

    /// <summary>Nullable を剥がした型の取り出し</summary>
    private static ITypeSymbol? Unwrap(ITypeSymbol? type) =>
        type
            is INamedTypeSymbol
            {
                OriginalDefinition.SpecialType: SpecialType.System_Nullable_T
            } named
            ? named.TypeArguments[0]
            : type;

    /// <summary>算術の入れ替えを許さない operand 型かの判定</summary>
    private static bool IsExcludedOperand(ITypeSymbol type) =>
        type.TypeKind
            is TypeKind.Pointer
                or TypeKind.FunctionPointer
                or TypeKind.Dynamic
                or TypeKind.Error;

    /// <summary>string か delegate かの判定</summary>
    private static bool IsStringOrDelegate(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_String || IsDelegate(type);

    /// <summary>delegate 型かの判定</summary>
    private static bool IsDelegate(ITypeSymbol type) => type.TypeKind == TypeKind.Delegate;
}
