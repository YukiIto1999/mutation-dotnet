using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>識別子を消す編集が診断を変え得る型を参照の数の差で特定する処理</summary>
internal sealed partial class SourceAdmission
{
    /// <summary>
    /// 識別子を消す編集が診断を変え得る型
    /// 編集を含む最も外側の型と参照を減らした source の宣言の最も外側の型
    /// </summary>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="member">編集を含む member の編集後の範囲</param>
    /// <param name="change">元の文書に対する置き換え</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>
    /// 最も外側の型の名前の集合
    /// source の型か member への参照を増やすなら不在
    /// </returns>
    private HashSet<string>? Touched(
        SyntaxTree original,
        SyntaxTree edited,
        TextSpan member,
        TextChange change,
        CancellationToken cancellation
    )
    {
        var span = OriginalSpan(member, change);
        var own = Name(Enclosing(ordinary.GetSemanticModel(original), span, cancellation));
        var reduced = References(ordinary.GetSemanticModel(original), span, cancellation);
        foreach (
            var (reference, count) in References(
                ordinary.ReplaceSyntaxTree(original, edited).GetSemanticModel(edited),
                member,
                cancellation
            )
        )
        {
            if (reduced.GetValueOrDefault(reference) < count)
                return null;
            reduced[reference] -= count;
        }

        return [own, .. reduced.Where(pair => pair.Value > 0).Select(pair => pair.Key.Type)];
    }

    /// <summary>編集を含む member の元の文書での範囲</summary>
    private static TextSpan OriginalSpan(TextSpan member, TextChange change) =>
        new(member.Start, member.Length - change.NewText!.Length + change.Span.Length);

    /// <summary>
    /// compilation をまたいで symbol を比べる名前
    /// 文書注釈 ID を持たない symbol では表示の名前
    /// </summary>
    private static string Name(ISymbol symbol) =>
        symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString();

    /// <summary>範囲の中での source の型と member への参照の数(暗黙の変換の演算子への参照も対象)</summary>
    private static Dictionary<(string Symbol, string Type), int> References(
        SemanticModel model,
        TextSpan span,
        CancellationToken cancellation
    )
    {
        var counts = new Dictionary<(string Symbol, string Type), int>();
        void Add(ISymbol? symbol)
        {
            symbol = (
                symbol is IMethodSymbol { ReducedFrom: { } extension } ? extension : symbol
            )?.OriginalDefinition;
            if (
                symbol is null
                || (
                    symbol is not INamedTypeSymbol
                    && symbol.ContainingSymbol is not INamedTypeSymbol
                )
                || !symbol.Locations.Any(l => l.IsInSource)
            )
                return;
            var type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
            while (type.ContainingType is { } outer)
                type = outer;
            var key = (Name(symbol), Name(type));
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        foreach (
            var node in model
                .SyntaxTree.GetRoot(cancellation)
                .DescendantNodes(span)
                .Where(node => span.Contains(node.Span))
        )
        {
            var info = model.GetSymbolInfo(node, cancellation);
            Add(info.Symbol);
            foreach (var candidate in info.CandidateSymbols)
                Add(candidate);
            if (node is ExpressionSyntax expression)
                Add(model.GetConversion(expression, cancellation).MethodSymbol);
        }

        return counts;
    }
}
