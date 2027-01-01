using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>string.Empty を空でない文字列へ置き換える変異と string.IsNullOrEmpty と IsNullOrWhiteSpace を個別の条件へ置き換える変異の生成</summary>
/// <remarks>
/// 置き換えの形は Stryker.NET 5.2 の StringEmptyMutator に準拠
/// 呼び出し先と field は System.String の member に解決するものに限定
/// 分解後の条件はどれも引数を一度だけ評価するため引数の形は不問
/// </remarks>
public sealed class StringEmptyMutator : IMutationOperator
{
    /// <summary>空でないことを判定する比較の演算子</summary>
    private static readonly SyntaxToken NotEquals = SyntaxFactory.Token(
        SyntaxFactory.TriviaList(SyntaxFactory.Space),
        SyntaxKind.ExclamationEqualsToken,
        SyntaxFactory.TriviaList(SyntaxFactory.Space)
    );

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        node switch
        {
            InvocationExpressionSyntax invocation
                when SimpleName(invocation.Expression)
                    is nameof(string.IsNullOrEmpty)
                        or nameof(string.IsNullOrWhiteSpace) => Decompositions(invocation, model),
            ExpressionSyntax expression
                when SimpleName(expression) == nameof(string.Empty)
                    && !IsMemberName(expression)
                    && IsEmptyField(expression, model) => Filled(expression, model),
            _ => [],
        };

    /// <summary>識別子か member access の名前部分の綴り(意味解析の前の絞り込み用)</summary>
    private static string? SimpleName(ExpressionSyntax expression) =>
        expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => null,
        };

    /// <summary>System.String.Empty への参照かの判定</summary>
    private static bool IsEmptyField(ExpressionSyntax expression, SemanticModel model) =>
        model.GetSymbolInfo(expression).Symbol
            is IFieldSymbol { ContainingType.SpecialType: SpecialType.System_String };

    /// <summary>member access 全体で既に扱う右側の名前かの判定</summary>
    private static bool IsMemberName(ExpressionSyntax expression) =>
        expression.Parent is MemberAccessExpressionSyntax access && access.Name == expression;

    /// <summary>string.Empty を LiteralMutator と同じ空でない文字列へ置き換える候補</summary>
    private static IEnumerable<MutationCandidate> Filled(
        ExpressionSyntax expression,
        SemanticModel model
    )
    {
        var replacement = SyntaxFactory.LiteralExpression(
            SyntaxKind.StringLiteralExpression,
            SyntaxFactory.Literal(LiteralMutator.FilledReplacement)
        );
        if (!InPlaceBinding.IsValid(model, expression, replacement))
        {
            yield break;
        }

        yield return new MutationCandidate.ExpressionSwap(
            expression,
            _ => replacement,
            nameof(StringEmptyMutator),
            replacement.ToString(),
            MutationContexts.IsStaticContext(expression)
        );
    }

    /// <summary>判定を null・空・空白だけの各条件へ分けた候補</summary>
    /// <param name="invocation">元の構文木上の呼び出し</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <returns>束縛が成立する置き換えごとの候補(対象外なら空)</returns>
    private static IEnumerable<MutationCandidate> Decompositions(
        InvocationExpressionSyntax invocation,
        SemanticModel model
    )
    {
        if (
            invocation.ArgumentList.Arguments.Count != 1
            || model.GetSymbolInfo(invocation).Symbol
                is not IMethodSymbol
                {
                    Name: nameof(string.IsNullOrEmpty) or nameof(string.IsNullOrWhiteSpace),
                    ContainingType.SpecialType: SpecialType.System_String,
                } method
        )
        {
            yield break;
        }

        // 定数の引数は判定結果が一定のため対象外
        // 型変換を伴う引数は比較の束縛が変わるため対象外
        var value = invocation.ArgumentList.Arguments[0].Expression;
        if (
            model.GetTypeInfo(value).Type?.SpecialType != SpecialType.System_String
            || model.GetConstantValue(value).HasValue
        )
        {
            yield break;
        }

        var inStatic = MutationContexts.IsStaticContext(invocation);
        foreach (
            var replacement in Replacements(
                Operand(value),
                method.Name == nameof(string.IsNullOrWhiteSpace)
            )
        )
        {
            if (
                InPlaceBinding.TryBindExpression(
                    model,
                    invocation,
                    replacement,
                    out var sourceOnlyReason
                )
            )
            {
                yield return new MutationCandidate.ExpressionSwap(
                    invocation,
                    _ => replacement,
                    nameof(StringEmptyMutator),
                    replacement.ToString(),
                    inStatic
                )
                {
                    SourceOnlyReason = sourceOnlyReason,
                };
            }
        }
    }

    /// <summary>
    /// Stryker.NET と同じ順の分解後の条件
    /// 分解後の条件は (x != null) と (x != "") の順
    /// 空白の判定なら続いて (x.Trim() != "") を追加
    /// </summary>
    private static IEnumerable<ExpressionSyntax> Replacements(
        ExpressionSyntax operand,
        bool whiteSpace
    )
    {
        yield return Differs(
            operand,
            SyntaxFactory.LiteralExpression(SyntaxKind.NullLiteralExpression)
        );
        yield return Differs(operand, EmptyString());
        if (whiteSpace)
        {
            var trimmed = SyntaxFactory.InvocationExpression(
                SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    operand,
                    SyntaxFactory.IdentifierName(nameof(string.Trim))
                )
            );
            yield return Differs(trimmed, EmptyString());
        }
    }

    /// <summary>括弧で包んだ不等価の比較</summary>
    private static ParenthesizedExpressionSyntax Differs(
        ExpressionSyntax left,
        ExpressionSyntax right
    ) =>
        SyntaxFactory.ParenthesizedExpression(
            SyntaxFactory.BinaryExpression(SyntaxKind.NotEqualsExpression, left, NotEquals, right)
        );

    /// <summary>空文字列リテラル</summary>
    private static LiteralExpressionSyntax EmptyString() =>
        SyntaxFactory.LiteralExpression(
            SyntaxKind.StringLiteralExpression,
            SyntaxFactory.Literal("")
        );

    /// <summary>比較と member access の左側に置いても結合が変わらない引数の形</summary>
    /// <param name="value">元の引数の式</param>
    /// <returns>一次式ならそのままの式でそれ以外は括弧で包んだ式</returns>
    private static ExpressionSyntax Operand(ExpressionSyntax value) =>
        value
            is IdentifierNameSyntax
                or MemberAccessExpressionSyntax
                or InvocationExpressionSyntax
                or ElementAccessExpressionSyntax
                or ParenthesizedExpressionSyntax
            ? value.WithoutTrivia()
            : SyntaxFactory.ParenthesizedExpression(value.WithoutTrivia());
}
