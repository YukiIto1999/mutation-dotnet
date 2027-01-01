using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>同じ型に属する method の名前の入れ替え仕様</summary>
/// <param name="Pairs">method 名から入れ替え先の名前の列への対応</param>
/// <param name="Belongs">解決した method が対象の型に属するかの判定</param>
/// <param name="OperatorName">候補に載せる演算子の名前</param>
public sealed record MethodPairSpec(
    IReadOnlyDictionary<string, IReadOnlyList<string>> Pairs,
    Func<IMethodSymbol, bool> Belongs,
    string OperatorName
);

/// <summary>method の呼び出しを同じ型の別の method へ入れ替える変異の共通機構</summary>
public static class MethodPairSwaps
{
    private static readonly SyntaxAnnotation Counterpart = new();

    /// <summary>名前を入れ替える候補の生成(呼び出しが仕様の型に解決するとき)</summary>
    /// <param name="node">走査中 node</param>
    /// <param name="model">対象ファイルの意味解析</param>
    /// <param name="spec">入れ替え仕様</param>
    /// <returns>入れ替え先ごとの候補(条件を満たさなければ空)</returns>
    public static IEnumerable<MutationCandidate> Candidates(
        SyntaxNode node,
        SemanticModel model,
        MethodPairSpec spec
    )
    {
        if (node is not InvocationExpressionSyntax invocation)
        {
            yield break;
        }

        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            _ => null,
        };
        if (
            name is null
            || !spec.Pairs.TryGetValue(name.Identifier.ValueText, out var replacementNames)
        )
        {
            yield break;
        }

        if (
            model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
            || !spec.Belongs(method)
        )
        {
            yield break;
        }

        var target = ConditionalChain(invocation);
        SyntaxNode reportTarget = target == invocation ? invocation : name;
        var inStatic = MutationContexts.IsStaticContext(invocation);
        foreach (var replacementName in replacementNames)
        {
            var identifier = SyntaxFactory
                .Identifier(replacementName)
                .WithTriviaFrom(name.Identifier);
            var renamedName = name.WithIdentifier(identifier);
            var renamed = invocation.ReplaceNode(name, renamedName);
            var (replacement, counterpart) = Bind(model, target, invocation, renamed);
            if (!IsCounterpart(method, counterpart))
            {
                continue;
            }

            yield return new MutationCandidate.ExpressionSwap(
                target,
                _ => replacement,
                spec.OperatorName,
                target == invocation
                    ? renamed.NormalizeWhitespace().ToString()
                    : renamedName.ToString(),
                inStatic
            )
            {
                ReportTarget = reportTarget,
            };
        }
    }

    /// <summary>呼び出しの受信側を切り離さずに分岐できる式</summary>
    private static ExpressionSyntax ConditionalChain(InvocationExpressionSyntax invocation)
    {
        ExpressionSyntax target = invocation;
        for (
            ExpressionSyntax child = invocation;
            child.Parent is ExpressionSyntax parent;
            child = parent
        )
        {
            if (parent is ConditionalAccessExpressionSyntax conditional)
            {
                if (conditional.WhenNotNull == child)
                {
                    target = conditional;
                }
            }
            else if (
                parent
                    is not (
                        MemberAccessExpressionSyntax
                        or InvocationExpressionSyntax
                        or ElementAccessExpressionSyntax
                    )
                && !parent.IsKind(SyntaxKind.SuppressNullableWarningExpression)
            )
            {
                break;
            }
        }
        return target;
    }

    /// <summary>元の呼び出しと同じ型から同じ戻り値の型へ解決した置換先の判定</summary>
    private static bool IsCounterpart(IMethodSymbol original, ISymbol? counterpart) =>
        counterpart is IMethodSymbol other
        && SymbolEqualityComparer.Default.Equals(other.ContainingType, original.ContainingType)
        && SymbolEqualityComparer.Default.Equals(other.ReturnType, original.ReturnType);

    /// <summary>元の受信側の文脈を保った置換式とその呼び出し先</summary>
    private static (ExpressionSyntax Replacement, ISymbol? Counterpart) Bind(
        SemanticModel model,
        ExpressionSyntax target,
        InvocationExpressionSyntax invocation,
        InvocationExpressionSyntax renamed
    )
    {
        var position = target.SpanStart;
        if (target == invocation)
        {
            return (
                renamed,
                model
                    .GetSpeculativeSymbolInfo(
                        position,
                        renamed,
                        SpeculativeBindingOption.BindAsExpression
                    )
                    .Symbol
            );
        }

        var chain = target.ReplaceNode(invocation, renamed.WithAdditionalAnnotations(Counterpart));
        var statement = SyntaxFactory.ExpressionStatement(chain);
        if (model.TryGetSpeculativeSemanticModel(position, statement, out var bound))
        {
            return (
                chain,
                bound.GetSymbolInfo(statement.GetAnnotatedNodes(Counterpart).Single()).Symbol
            );
        }

        var initializer = SyntaxFactory.EqualsValueClause(chain);
        var counterpart = model.TryGetSpeculativeSemanticModel(position, initializer, out bound)
            ? bound.GetSymbolInfo(initializer.GetAnnotatedNodes(Counterpart).Single()).Symbol
            : null;
        return (chain, counterpart);
    }
}
