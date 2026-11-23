using Mutation.Infrastructure.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
    /// <summary>呼び出しが仕様の型に解決するときの、名前を入れ替える候補の生成</summary>
    /// <param name="node">走査中 node</param>
    /// <param name="model">対象ファイルの意味解析</param>
    /// <param name="spec">入れ替え仕様</param>
    /// <returns>入れ替え先ごとの候補。条件を満たさなければ空</returns>
    public static IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model, MethodPairSpec spec)
    {
        if (
            node is not InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name: var name }
            } invocation
        )
        {
            yield break;
        }

        if (
            !spec.Pairs.TryGetValue(name.Identifier.ValueText, out var replacementNames)
            || MutationContexts.HasExpressionHazard(invocation)
        )
        {
            yield break;
        }

        if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method || !spec.Belongs(method))
        {
            yield break;
        }

        var inStatic = MutationContexts.IsStaticContext(invocation);
        foreach (var replacementName in replacementNames)
        {
            var renamed = Rename(invocation, replacementName);
            if (BindsToCounterpart(model, invocation, renamed, method))
            {
                yield return new MutationCandidate.ExpressionSwap(
                    invocation,
                    visited => Rename(visited, replacementName),
                    spec.OperatorName,
                    renamed.NormalizeWhitespace().ToString(),
                    inStatic
                );
            }
        }
    }

    /// <summary>名前を替えた呼び出しが、同じ型の method へ同じ戻り値の型で解決するかの判定</summary>
    /// <remarks>引数の数や型の合わない多重定義、利用者の同名拡張 method、戻り値の型の変化による周囲の解決の変化を除く形</remarks>
    private static bool BindsToCounterpart(
        SemanticModel model,
        InvocationExpressionSyntax original,
        InvocationExpressionSyntax renamed,
        IMethodSymbol method
    ) =>
        model.GetSpeculativeSymbolInfo(original.SpanStart, renamed, SpeculativeBindingOption.BindAsExpression).Symbol
            is IMethodSymbol counterpart
        && SymbolEqualityComparer.Default.Equals(counterpart.ContainingType, method.ContainingType)
        && SymbolEqualityComparer.Default.Equals(counterpart.ReturnType, method.ReturnType);

    /// <summary>member access の名前だけを替えた呼び出しの再構築</summary>
    private static InvocationExpressionSyntax Rename(ExpressionSyntax visited, string replacementName)
    {
        var invocation = (InvocationExpressionSyntax)visited;
        var access = (MemberAccessExpressionSyntax)invocation.Expression;
        var name = access.Name;
        var identifier = SyntaxFactory.Identifier(replacementName).WithTriviaFrom(name.Identifier);
        return invocation.WithExpression(access.WithName(name.ReplaceToken(name.Identifier, identifier)));
    }
}
