using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>単項演算子が値や更新に及ぼす効果を変更する候補の生成</summary>
public sealed class UnaryMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        node switch
        {
            PrefixUnaryExpressionSyntax prefix => PrefixCandidates(prefix, model),
            PostfixUnaryExpressionSyntax postfix
                when postfix.IsKind(SyntaxKind.PostIncrementExpression) => StepCandidates(
                postfix,
                SyntaxKind.PostDecrementExpression,
                model
            ),
            PostfixUnaryExpressionSyntax postfix
                when postfix.IsKind(SyntaxKind.PostDecrementExpression) => StepCandidates(
                postfix,
                SyntaxKind.PostIncrementExpression,
                model
            ),
            _ => [],
        };

    /// <summary>前置演算子の候補の列挙</summary>
    /// <param name="prefix">元の前置式</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>前置演算子に適用できる変異候補</returns>
    private static IEnumerable<MutationCandidate> PrefixCandidates(
        PrefixUnaryExpressionSyntax prefix,
        SemanticModel model
    ) =>
        prefix.Kind() switch
        {
            SyntaxKind.LogicalNotExpression or SyntaxKind.BitwiseNotExpression => DropCandidates(
                prefix,
                model
            ),
            SyntaxKind.UnaryMinusExpression or SyntaxKind.UnaryPlusExpression => SignCandidates(
                prefix,
                model
            ),
            SyntaxKind.PreIncrementExpression => StepCandidates(
                prefix,
                SyntaxKind.PreDecrementExpression,
                model
            ),
            SyntaxKind.PreDecrementExpression => StepCandidates(
                prefix,
                SyntaxKind.PreIncrementExpression,
                model
            ),
            _ => [],
        };

    /// <summary>符号交換と異なる効果のある単項 minus 除去の候補</summary>
    /// <param name="prefix">元の正符号式か負符号式</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>被演算子を複製しない符号の変更候補</returns>
    private static IEnumerable<MutationCandidate> SignCandidates(
        PrefixUnaryExpressionSyntax prefix,
        SemanticModel model
    )
    {
        var operandType = OperandType(prefix.Operand, model);
        if (operandType is null)
        {
            yield break;
        }

        var minus = prefix.IsKind(SyntaxKind.UnaryMinusExpression);
        var kind = minus ? SyntaxKind.UnaryPlusExpression : SyntaxKind.UnaryMinusExpression;
        var replacement = Rebuild(prefix, kind);
        string? sourceOnlyReason = null;
        var signSwapBinds =
            (HasInvariantSignType(operandType) && !model.GetConstantValue(prefix).HasValue)
            || InPlaceBinding.TryBindExpression(model, prefix, replacement, out sourceOnlyReason);
        if (signSwapBinds)
        {
            yield return new MutationCandidate.ExpressionSwap(
                prefix,
                visited => Rebuild(visited, kind),
                nameof(UnaryMutator),
                replacement.NormalizeWhitespace().ToString(),
                MutationContexts.IsStaticContext(prefix)
            )
            {
                SourceOnlyReason = sourceOnlyReason,
            };
        }

        if (minus && (!signSwapBinds || !UnaryPlusIsIdentity(operandType)))
        {
            foreach (var drop in DropCandidates(prefix, model))
            {
                yield return drop;
            }
        }
    }

    /// <summary>単項 plus と被演算子の直接使用を同じ変異とみなせる型の判定</summary>
    /// <param name="operand">単項 plus を適用する前の型</param>
    /// <returns>単項 plus で数値昇格も overload 呼び出しも発生しなければ真</returns>
    private static bool UnaryPlusIsIdentity(ITypeSymbol operand) =>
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
    private static bool HasInvariantSignType(ITypeSymbol operand) =>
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

    /// <summary>被演算子だけでも元の文脈で成立する単項演算子の除去</summary>
    /// <param name="prefix">除去する単項演算子を持つ式</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>単項演算子を除いても束縛が成立する候補</returns>
    private static IEnumerable<MutationCandidate> DropCandidates(
        PrefixUnaryExpressionSyntax prefix,
        SemanticModel model
    )
    {
        if (OperandType(prefix.Operand, model) is not { } operandType)
        {
            yield break;
        }

        var typeInvariant =
            model.GetSymbolInfo(prefix).Symbol
                is IMethodSymbol { MethodKind: MethodKind.BuiltinOperator }
            && SymbolEqualityComparer.Default.Equals(operandType, model.GetTypeInfo(prefix).Type)
            && !model.GetConstantValue(prefix).HasValue;
        string? sourceOnlyReason = null;
        if (
            !typeInvariant
            && !InPlaceBinding.TryBindExpression(
                model,
                prefix,
                prefix.Operand,
                out sourceOnlyReason
            )
        )
        {
            yield break;
        }

        yield return new MutationCandidate.ExpressionSwap(
            prefix,
            visited => ((PrefixUnaryExpressionSyntax)visited).Operand,
            nameof(UnaryMutator),
            prefix.Operand.NormalizeWhitespace().ToString(),
            MutationContexts.IsStaticContext(prefix)
        )
        {
            SourceOnlyReason = sourceOnlyReason,
        };
    }

    /// <summary>静的に演算を変更できる被演算子の型</summary>
    /// <param name="operand">変更前の被演算子</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>静的に型を解決できなければ不在</returns>
    private static ITypeSymbol? OperandType(ExpressionSyntax operand, SemanticModel model) =>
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

    /// <summary>増減演算子を入れ替える候補の列挙</summary>
    /// <param name="step">元の前置または後置の更新式</param>
    /// <param name="replacementKind">位置を保った逆の更新演算子</param>
    /// <param name="model">元の文脈での意味解析</param>
    /// <returns>同じ文脈で束縛できる更新演算子の置換</returns>
    private static IEnumerable<MutationCandidate> StepCandidates(
        ExpressionSyntax step,
        SyntaxKind replacementKind,
        SemanticModel model
    )
    {
        if (OperandType(Operand(step), model) is not { } operandType)
        {
            yield break;
        }

        var replacement = Rebuild(step, replacementKind);
        string? sourceOnlyReason = null;
        var builtIn =
            BinaryOperatorMutator.HasPredefinedOperandType(operandType)
            && model.GetSymbolInfo(step).Symbol
                is IMethodSymbol { MethodKind: MethodKind.BuiltinOperator };
        if (
            !builtIn
            && !InPlaceBinding.TryBindExpression(model, step, replacement, out sourceOnlyReason)
        )
        {
            yield break;
        }

        yield return new MutationCandidate.ExpressionSwap(
            step,
            visited => Rebuild(visited, replacementKind),
            nameof(UnaryMutator),
            replacement.NormalizeWhitespace().ToString(),
            MutationContexts.IsStaticContext(step)
        )
        {
            SourceOnlyReason = sourceOnlyReason,
        };
    }

    /// <summary>増減式の operand の取り出し</summary>
    /// <param name="step">前置か後置の更新式</param>
    /// <returns>更新対象の式</returns>
    private static ExpressionSyntax Operand(ExpressionSyntax step) =>
        step switch
        {
            PrefixUnaryExpressionSyntax prefix => prefix.Operand,
            PostfixUnaryExpressionSyntax postfix => postfix.Operand,
            _ => step,
        };

    /// <summary>訪問済みの単項式に対する演算子の交換</summary>
    /// <param name="visited">元の演算子を含む単項式</param>
    /// <param name="replacementKind">交換後の前置または後置の構文 kind</param>
    /// <returns>被演算子と演算子の位置を保った置換</returns>
    private static ExpressionSyntax Rebuild(ExpressionSyntax visited, SyntaxKind replacementKind) =>
        visited switch
        {
            PrefixUnaryExpressionSyntax prefix => SyntaxFactory.PrefixUnaryExpression(
                replacementKind,
                prefix.Operand
            ),
            PostfixUnaryExpressionSyntax postfix => SyntaxFactory.PostfixUnaryExpression(
                replacementKind,
                postfix.Operand
            ),
            _ => visited,
        };
}
