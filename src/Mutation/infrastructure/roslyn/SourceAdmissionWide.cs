using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>範囲の検査を通った識別子を消す編集をまとめた compilation 全体の検査</summary>
/// <remarks>
/// 組の中のどの編集も source の型と member への参照を減らすだけなので、単独の編集で出る未使用の宣言の診断はまとめた compilation でも出る
/// 範囲の診断は範囲の検査で済んでいるので、置き換えの範囲が重ならない限り同じ文書と member の編集も一つの組に入れる
/// 全体の診断は、編集の属する型と参照を減らした宣言の属する型で編集へ帰属させる。帰属した編集の組は分けて検査し直し、一件の組で残る診断はその編集の拒否とする
/// 診断の無い組の編集は、単独でも全体の診断を出さない
/// </remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>識別子を消す編集が診断を変え得る型。編集を含む最も外側の型と、参照を減らした source の宣言の最も外側の型</summary>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="member">編集を含む member の編集後の範囲</param>
    /// <param name="change">元の文書に対する置き換え</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>最も外側の型の名前の集合。source の型か member への参照を増やすなら不在</returns>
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

    /// <summary>編集を含む member の、元の文書での範囲</summary>
    private static TextSpan OriginalSpan(TextSpan member, TextChange change) =>
        new(member.Start, member.Length - change.NewText!.Length + change.Span.Length);

    /// <summary>compilation をまたいで symbol を比べる名前。文書注釈 ID を持たない symbol では表示の名前</summary>
    private static string Name(ISymbol symbol) =>
        symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString();

    /// <summary>範囲の中の source の型と member への参照の数。暗黙の変換の演算子を含む</summary>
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

    /// <summary>範囲の検査を通った識別子を消す編集の全体検査。拒否は記録し、決められない編集は一件ずつの検査へ回す</summary>
    private async Task SettleWideAsync(
        IReadOnlyCollection<Batched> admitted,
        bool[] requires,
        ConcurrentQueue<int> single,
        AdmissionReach reach,
        ParallelOptions parallel
    ) =>
        await Parallel
            .ForEachAsync(
                Disjoint(admitted),
                parallel,
                (group, token) => new ValueTask(SettleAsync(group, requires, single, reach, token))
            )
            .ConfigureAwait(false);

    /// <summary>置き換えの範囲が文書の中で重ならない編集の組の列</summary>
    private static List<Batched[]> Disjoint(IEnumerable<Batched> edits)
    {
        var groups = new List<(List<Batched> Edits, Dictionary<SyntaxTree, int> Ends)>();
        foreach (var edit in edits.OrderBy(edit => edit.Change.Span.Start))
        {
            var start = edit.Change.Span.Start;
            var index = groups.FindIndex(group =>
                group.Ends.GetValueOrDefault(edit.Original) <= start
            );
            if (index < 0)
            {
                index = groups.Count;
                groups.Add(([], []));
            }

            groups[index].Edits.Add(edit);
            groups[index].Ends[edit.Original] = Math.Max(edit.Change.Span.End, start + 1);
        }

        return [.. groups.Select(group => group.Edits.ToArray())];
    }

    /// <summary>一つの組の全体検査。診断を帰属させた編集が組の一部なら組み直し、全てなら二つに分けて検査し直す</summary>
    private async Task SettleAsync(
        Batched[] group,
        bool[] requires,
        ConcurrentQueue<int> single,
        AdmissionReach reach,
        CancellationToken cancellation
    )
    {
        var owners = await WideOwnersAsync(group, reach, cancellation).ConfigureAwait(false);
        if (owners.Length == 0)
            return;
        if (group.Length == 1)
        {
            if (reach.Whole.IsEmpty)
                single.Enqueue(group[0].Index);
            else
                requires[group[0].Index] = true;
            return;
        }

        Batched[][] parts =
            owners.Length < group.Length
                ? [owners]
                : [group[..(group.Length / 2)], group[(group.Length / 2)..]];
        foreach (var part in parts)
        {
            await SettleAsync(part, requires, single, reach, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>組の編集を全て入れた compilation 全体の検査で、ビルドを失敗させる診断を帰属させた編集</summary>
    /// <remarks>analyzer の全体検査が無ければ compiler の診断を見る。一件の組でそれが残れば、抑止器を含む一件ずつの検査で決める</remarks>
    private async Task<Batched[]> WideOwnersAsync(
        Batched[] group,
        AdmissionReach reach,
        CancellationToken cancellation
    )
    {
        var modified = Apply(group, cancellation);
        var diagnostics = reach.Whole.IsEmpty
            ? modified.GetDiagnostics(cancellation)
            : await modified
                .WithAnalyzers(reach.Whole, options!)
                .GetAllDiagnosticsAsync(cancellation)
                .ConfigureAwait(false);
        var owners = new HashSet<Batched>();
        foreach (var diagnostic in diagnostics.Where(IsFailure))
        {
            owners.UnionWith(Owners(modified, diagnostic, group, cancellation));
        }

        return [.. group.Where(owners.Contains)];
    }

    /// <summary>重ならない編集を文書ごとにまとめて適用した compilation</summary>
    private CSharpCompilation Apply(Batched[] group, CancellationToken cancellation)
    {
        var modified = ordinary;
        foreach (var document in group.GroupBy(edit => edit.Original))
        {
            var text = document
                .Key.GetText(cancellation)
                .WithChanges(
                    document.OrderBy(edit => edit.Change.Span.Start).Select(edit => edit.Change)
                );
            modified = modified.ReplaceSyntaxTree(document.Key, document.Key.WithChangedText(text));
        }

        return modified;
    }

    /// <summary>診断を帰属させる編集。診断の位置の最も外側の型に触れる編集で、無ければ全ての編集</summary>
    private static Batched[] Owners(
        CSharpCompilation compilation,
        Diagnostic diagnostic,
        Batched[] group,
        CancellationToken cancellation
    )
    {
        var type = TopLevelType(compilation, diagnostic.Location, cancellation);
        var owners = type is null
            ? []
            : group.Where(edit => edit.Touched!.Contains(type)).ToArray();
        return owners.Length == 0 ? group : owners;
    }

    /// <summary>診断の位置を含む最も外側の型の名前。型の外か compilation の外なら不在</summary>
    private static string? TopLevelType(
        CSharpCompilation compilation,
        Location location,
        CancellationToken cancellation
    )
    {
        if (location.SourceTree is not { } tree || !compilation.ContainsSyntaxTree(tree))
            return null;
        var declaration = tree.GetRoot(cancellation)
            .FindNode(location.SourceSpan, getInnermostNodeForTie: true)
            .AncestorsAndSelf()
            .LastOrDefault(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);
        return declaration is null
            ? null
            : Name(
                compilation.GetSemanticModel(tree).GetDeclaredSymbol(declaration, cancellation)!
            );
    }
}
