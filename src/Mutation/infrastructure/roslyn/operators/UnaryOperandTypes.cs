using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>単項演算子の変異が成り立つかを決める、被演算子の型の分類</summary>
internal static class UnaryOperandTypes
{
    /// <summary>静的に演算を変更できる被演算子の型</summary>
    /// <param name="operand">変更前の被演算子</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>静的に型を解決できなければ不在</returns>
    internal static ITypeSymbol? OperandType(ExpressionSyntax operand, SemanticModel model) =>
        model.GetTypeInfo(operand).Type
            is {
                TypeKind: not (
                    TypeKind.Pointer
                    or TypeKind.FunctionPointer
                    or TypeKind.Dynamic
                    or TypeKind.Error
                )
            } type
            ? type
            : null;

    /// <summary>単項 plus と被演算子の直接使用を同じ変異とみなせる型の判定</summary>
    /// <param name="operand">単項 plus を適用する前の型</param>
    /// <returns>単項 plus で数値昇格も overload 呼び出しも発生しなければ真</returns>
    internal static bool UnaryPlusIsIdentity(ITypeSymbol operand) =>
        UnarySpecialType(operand)
            is SpecialType.System_Int32
                or SpecialType.System_UInt32
                or SpecialType.System_Int64
                or SpecialType.System_UInt64
                or SpecialType.System_IntPtr
                or SpecialType.System_UIntPtr
                or SpecialType.System_Single
                or SpecialType.System_Double
                or SpecialType.System_Decimal;

    /// <summary>単項の符号交換が式の型を変えない組み込み型の判定</summary>
    /// <param name="operand">暗黙変換前の被演算子の型</param>
    /// <returns>単項 plus と minus が同じ型に束縛されるなら真</returns>
    internal static bool HasInvariantSignType(ITypeSymbol operand) =>
        UnarySpecialType(operand)
            is SpecialType.System_SByte
                or SpecialType.System_Byte
                or SpecialType.System_Char
                or SpecialType.System_Int16
                or SpecialType.System_UInt16
                or SpecialType.System_Int32
                or SpecialType.System_Int64
                or SpecialType.System_IntPtr
                or SpecialType.System_Single
                or SpecialType.System_Double
                or SpecialType.System_Decimal;

    /// <summary>lift された場合も含めた単項演算の組み込み被演算子型</summary>
    /// <param name="operand">暗黙変換前の被演算子の型</param>
    /// <returns>null 許容を除いた型が持つ組み込み型の印</returns>
    private static SpecialType UnarySpecialType(ITypeSymbol operand) =>
        operand
            is INamedTypeSymbol
            {
                OriginalDefinition.SpecialType: SpecialType.System_Nullable_T
            } nullable
            ? nullable.TypeArguments[0].SpecialType
            : operand.SpecialType;
}
