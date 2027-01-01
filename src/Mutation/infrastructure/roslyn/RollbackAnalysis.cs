using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>compile error の位置から無効化すべき変異を逆引きする解析</summary>
public static class RollbackAnalysis
{
    /// <summary>
    /// error 位置を最内側から遡って最初に見つかる変異の収集
    /// 囲む変異が無ければ収集対象は error を含む member の変異全て
    /// </summary>
    /// <param name="errors">emit が返した error 診断の列</param>
    /// <returns>無効化する変異の連番(変異の無い箇所の error だけなら空)</returns>
    public static IReadOnlySet<int> FindCulprits(IReadOnlyList<Diagnostic> errors) =>
        errors
            .Where(error => error.Location.SourceTree is not null)
            .Select(error =>
                error
                    .Location.SourceTree!.GetRoot()
                    .FindNode(error.Location.SourceSpan, getInnermostNodeForTie: true)
            )
            .SelectMany(node =>
                node.AncestorsAndSelf()
                    .Select(MutantOf)
                    .FirstOrDefault(mutant => mutant is not null)
                    is { } nearest
                    ? [nearest]
                    : node.FirstAncestorOrSelf<MemberDeclarationSyntax>()
                        ?.DescendantNodesAndSelf()
                        .Select(MutantOf)
                        .OfType<int>()
                        ?? []
            )
            .ToHashSet();

    private static int? MutantOf(SyntaxNode node) =>
        node.GetAnnotations(SchemataRewriter.AnnotationKind).FirstOrDefault()?.Data is { } id
            ? int.Parse(id, System.Globalization.CultureInfo.InvariantCulture)
            : null;
}
