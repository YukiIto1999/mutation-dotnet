using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>識別子を消す編集をまとめた compilation 全体の検査</summary>
/// <remarks>
/// 組の中のどの編集も source の型と member への参照を減らすだけなので、単独の編集で出る未使用の宣言の診断はまとめた compilation でも出る
/// 全体の診断は、編集の属する型と参照を減らした宣言の属する型で編集へ帰属させる
/// </remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>識別子を消す編集が診断を変え得る型。編集を含む最も外側の型と、参照を減らした source の宣言の最も外側の型</summary>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="member">編集を含む member の編集後の範囲</param>
    /// <param name="change">元の文書に対する置き換え</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>型の文書注釈 ID の集合。source の型か member への参照を増やすか、型の外の編集なら不在</returns>
    private HashSet<string>? Touched(SyntaxTree original, SyntaxTree edited, TextSpan member, TextChange change, CancellationToken cancellation)
    {
        var before = ordinary.GetSemanticModel(original);
        var span = new TextSpan(member.Start, member.Length - (change.NewText?.Length ?? 0) + change.Span.Length);
        var declaration = original.GetRoot(cancellation).FindNode(span).AncestorsAndSelf().LastOrDefault(node => node is BaseTypeDeclarationSyntax);
        if (declaration is null || before.GetDeclaredSymbol(declaration, cancellation)?.GetDocumentationCommentId() is not { } own) return null;
        var reduced = References(before, span, cancellation);
        foreach (var (reference, count) in References(ordinary.ReplaceSyntaxTree(original, edited).GetSemanticModel(edited), member, cancellation))
        {
            if (reduced.GetValueOrDefault(reference) < count) return null;
            reduced[reference] -= count;
        }

        return [own, .. reduced.Where(pair => pair.Value > 0).Select(pair => pair.Key.Type)];
    }

    /// <summary>範囲の中の source の型と member への参照の数。暗黙の変換の演算子を含む</summary>
    private static Dictionary<(string Symbol, string Type), int> References(SemanticModel model, TextSpan span, CancellationToken cancellation)
    {
        var counts = new Dictionary<(string Symbol, string Type), int>();
        void Add(ISymbol? symbol)
        {
            symbol = (symbol is IMethodSymbol { ReducedFrom: { } extension } ? extension : symbol)?.OriginalDefinition;
            if (symbol is null || (symbol is not INamedTypeSymbol && symbol.ContainingSymbol is not INamedTypeSymbol) || !symbol.Locations.Any(l => l.IsInSource)) return;
            var type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
            while (type.ContainingType is { } outer) type = outer;
            var key = (symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString(), type.GetDocumentationCommentId() ?? type.ToDisplayString());
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        foreach (var node in model.SyntaxTree.GetRoot(cancellation).DescendantNodes(span).Where(node => span.Contains(node.Span)))
        {
            var info = model.GetSymbolInfo(node, cancellation);
            Add(info.Symbol);
            foreach (var candidate in info.CandidateSymbols) Add(candidate);
            if (node is ExpressionSyntax expression) Add(model.GetConversion(expression, cancellation).MethodSymbol);
        }

        return counts;
    }

    /// <summary>範囲の検査を通った識別子を消す編集をまとめた compilation 全体の検査。ビルドを失敗させる診断を帰属させた編集は一件ずつの検査に回す</summary>
    private async Task WideVerdictsAsync(Batched[] batch, BatchVerdict[] verdicts, AdmissionReach reach, CancellationToken cancellation)
    {
        var admitted = Enumerable.Range(0, batch.Length).Where(k => verdicts[k] == BatchVerdict.Admitted).ToArray();
        if (admitted.Length == 0) return;
        if (Combine([.. admitted.Select(k => batch[k])], cancellation) is not var (modified, _, _))
        {
            foreach (var k in admitted) verdicts[k] = BatchVerdict.Undecided;
            return;
        }

        var diagnostics = reach.Whole.IsEmpty
            ? modified.GetDiagnostics(cancellation)
            : await modified.WithAnalyzers(reach.Whole, options!).GetAllDiagnosticsAsync(cancellation).ConfigureAwait(false);
        foreach (var diagnostic in diagnostics.Where(d => !d.IsSuppressed && (d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "AD0002")))
        {
            foreach (var k in Owners(modified, diagnostic, batch, admitted, cancellation)) verdicts[k] = BatchVerdict.Undecided;
        }
    }

    /// <summary>診断を帰属させる編集。診断の位置の最も外側の型に触れる編集で、無ければ全ての編集</summary>
    private static int[] Owners(CSharpCompilation compilation, Diagnostic diagnostic, Batched[] batch, int[] admitted, CancellationToken cancellation)
    {
        var type = TopLevelType(compilation, diagnostic.Location, cancellation);
        var owners = type is null ? [] : admitted.Where(k => batch[k].Touched!.Contains(type)).ToArray();
        return owners.Length == 0 ? admitted : owners;
    }

    /// <summary>診断の位置を含む最も外側の型の文書注釈 ID。型の外か compilation の外なら不在</summary>
    private static string? TopLevelType(CSharpCompilation compilation, Location location, CancellationToken cancellation)
    {
        if (location.SourceTree is not { } tree || !compilation.ContainsSyntaxTree(tree)) return null;
        var declaration = tree.GetRoot(cancellation).FindNode(location.SourceSpan, getInnermostNodeForTie: true).AncestorsAndSelf()
            .LastOrDefault(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);
        return declaration is null ? null : compilation.GetSemanticModel(tree).GetDeclaredSymbol(declaration, cancellation)?.GetDocumentationCommentId();
    }
}
