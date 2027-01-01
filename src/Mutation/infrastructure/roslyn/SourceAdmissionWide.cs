using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>範囲の検査を通った識別子を消す編集をまとめた compilation 全体の検査</summary>
/// <remarks>
/// 組の中のどの編集も source の型と member への参照を減らすだけなので単独の編集で出る未使用の宣言の診断はまとめた compilation でも発生
/// 範囲の診断は範囲の検査で済んでいるので置き換えの範囲が重ならない限り同じ文書と member の編集も一つの組に編入
/// 全体の診断を編集へ帰属させる基準は編集の属する型と参照を減らした宣言の属する型
/// 診断が帰属した編集の組を分けて再検査
/// 一件の組で残る診断はその編集の拒否
/// 診断の無い組の編集を単独で適用した場合も全体の診断は無し
/// </remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>
    /// 範囲の検査を通った識別子を消す編集の全体検査
    /// 拒否は記録し決められない編集は一件ずつの検査へ回す処理
    /// </summary>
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

    /// <summary>
    /// 一つの組の全体検査
    /// 診断を帰属させた編集が組の一部なら組み直し全てなら二つに分けて再検査
    /// </summary>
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

    /// <summary>組の編集を全て入れた compilation 全体の検査でビルドを失敗させる診断を帰属させた編集</summary>
    /// <remarks>
    /// analyzer の全体検査が無ければ compiler の診断を確認
    /// 一件の組でその診断が残れば抑止器を含む一件ずつの検査で決定
    /// </remarks>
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
                .WithChanges(document.Select(edit => edit.Change));
            modified = modified.ReplaceSyntaxTree(document.Key, document.Key.WithChangedText(text));
        }

        return modified;
    }

    /// <summary>
    /// 診断を帰属させる編集
    /// 診断の位置の最も外側の型に触れる編集(無ければ全ての編集)
    /// </summary>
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

    /// <summary>診断の位置を含む最も外側の型の名前(型の外か文書の位置を持たなければ不在)</summary>
    private static string? TopLevelType(
        CSharpCompilation compilation,
        Location location,
        CancellationToken cancellation
    )
    {
        if (location.SourceTree is not { } tree)
            return null;
        var declaration = tree.GetRoot(cancellation)
            .FindNode(location.SourceSpan)
            .AncestorsAndSelf()
            .LastOrDefault(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);
        return declaration is null
            ? null
            : Name(
                compilation.GetSemanticModel(tree).GetDeclaredSymbol(declaration, cancellation)!
            );
    }
}
