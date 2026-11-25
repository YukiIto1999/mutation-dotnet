using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>定数置換によって単体ソースだけで消える変数の使用</summary>
internal static class LiteralReadRemoval
{
    /// <summary>単体ビルドで未使用変数の診断を受け得るリテラル置換の識別</summary>
    /// <param name="swap">文脈への正規化前の式置換</param>
    /// <param name="model">元のソースの束縛</param>
    /// <returns>単体ビルドによる判定の要否</returns>
    internal static bool RequiresSource(MutationCandidate.ExpressionSwap swap, SemanticModel model)
    {
        var expression = swap.Expression;
        if (expression is LiteralExpressionSyntax || swap.Apply(expression) is not LiteralExpressionSyntax)
        {
            return false;
        }

        DataFlowAnalysis? flow = null;
        foreach (var name in expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            switch (model.GetSymbolInfo(name).Symbol)
            {
                case ILocalSymbol local:
                    flow ??= model.AnalyzeDataFlow(expression);
                    if (flow is not { Succeeded: true } || (flow.ReadInside.Contains(local, SymbolEqualityComparer.Default)
                        && !flow.VariablesDeclared.Contains(local, SymbolEqualityComparer.Default)
                        && !flow.ReadOutside.Contains(local, SymbolEqualityComparer.Default)))
                    {
                        return true;
                    }
                    break;
                case IRangeVariableSymbol range when !HasRetainedRangeUse(range, expression, model):
                    return true;
            }
        }
        return false;
    }

    /// <summary>置換後にも残るクエリ範囲変数の宣言外の使用</summary>
    /// <param name="range">元の式で参照した範囲変数</param>
    /// <param name="expression">リテラルで置き換える式</param>
    /// <param name="model">同名の別変数を区別する元の束縛</param>
    /// <returns>宣言自体が消える場合か同じ変数の使用が残る場合に真</returns>
    private static bool HasRetainedRangeUse(IRangeVariableSymbol range, ExpressionSyntax expression, SemanticModel model)
    {
        var declaration = range.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        if (declaration is null || declaration.FirstAncestorOrSelf<QueryExpressionSyntax>() is not { } query)
        {
            return false;
        }
        return expression.Span.Contains(declaration.Span) || query.DescendantNodes(node => node != expression)
            .OfType<IdentifierNameSyntax>()
            .Any(name => !expression.Span.Contains(name.Span) && name.Identifier.ValueText == range.Name
                && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, range));
    }
}
