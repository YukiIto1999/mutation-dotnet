using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集の診断が及ぶ範囲</summary>
/// <param name="Member">編集を含む member の編集後の範囲(member の外に及び得る編集では不在)</param>
/// <param name="RemovesReferences">
/// 識別子か this か base が減る編集かを示す値
/// 該当する編集が未使用の宣言の診断を新たに生む可能性
/// </param>
/// <param name="Change">元の文書に対する置き換え(一か所に定まらなければ不在)</param>
internal readonly record struct EditScope(
    TextSpan? Member,
    bool RemovesReferences,
    TextChange? Change
)
{
    /// <summary>元の木から編集後の木を作った置き換えから求めた範囲</summary>
    /// <remarks>
    /// 置き換えとして読むのは編集後の文書の text が記録している元の text からの変更
    /// 構文木どうしの照合 (<see cref="SyntaxTree.GetChanges"/>) は node の同一性による比較
    /// 再解析した node が元の node と同一になるかは process 全体で共有する解析器の cache の状態次第
    /// このため同じ編集でも走行ごとに置き換えの位置が変わる可能性
    /// 記録が元の text に届かなければ文書全体の置き換えとなり範囲は文書全体
    /// field の初期化子・属性・引数の既定値の中は他の宣言の評価を変え得るので範囲は文書全体
    /// </remarks>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>診断を見る範囲</returns>
    internal static EditScope Of(
        SyntaxTree original,
        SyntaxTree edited,
        CancellationToken cancellation
    )
    {
        var changes = edited.GetText(cancellation).GetTextChanges(original.GetText(cancellation));
        if (changes.Count != 1)
        {
            return new EditScope(null, true, null);
        }

        var change = changes[0];
        var inserted = change.NewText!;
        var removes = Removes(original.GetText(cancellation).ToString(change.Span), inserted);
        var node = edited
            .GetRoot(cancellation)
            .FindNode(
                new TextSpan(change.Span.Start, inserted.Length),
                getInnermostNodeForTie: true
            );
        var member = node.AncestorsAndSelf()
            .OfType<MemberDeclarationSyntax>()
            .FirstOrDefault(m =>
                m
                    is BaseMethodDeclarationSyntax
                        or BasePropertyDeclarationSyntax
                        or EventDeclarationSyntax
            );
        var spread =
            member is null
            || node.AncestorsAndSelf()
                .Any(n =>
                    n is AttributeSyntax or EqualsValueClauseSyntax { Parent: ParameterSyntax }
                );
        return new EditScope(spread ? null : member!.FullSpan, removes, change);
    }

    /// <summary>置き換えで識別子の出現数が一つでも減るか</summary>
    private static bool Removes(string removed, string inserted)
    {
        var counts = Identifiers(inserted);
        return Identifiers(removed).Any(pair => counts.GetValueOrDefault(pair.Key) < pair.Value);
    }

    /// <summary>断片に現れる識別子と this と base の出現数</summary>
    private static Dictionary<string, int> Identifiers(string text)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = SyntaxFactory
            .ParseTokens(text)
            .Where(token =>
                token.IsKind(SyntaxKind.IdentifierToken)
                || token.IsKind(SyntaxKind.ThisKeyword)
                || token.IsKind(SyntaxKind.BaseKeyword)
            )
            .Select(token => token.ValueText);
        foreach (var name in names)
        {
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }

        return counts;
    }
}
