using Mutation.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>compile error の位置から無効化すべき注入箇所を逆引きする解析</summary>
public static class RollbackAnalysis
{
    /// <summary>error 位置を最内側から遡って最初に見つかる、まだ有効な注入の目印の収集</summary>
    /// <param name="errors">emit が返した error 診断の列</param>
    /// <param name="disabledStatics">前の rollback で無効化済みの static 計装の鍵</param>
    /// <returns>無効化する変異の連番と static 計装の鍵</returns>
    /// <remarks>無効化済みの static 計装も目印は残るため、それを飛ばして内側の変異か包含 member へ帰属させる</remarks>
    public static RollbackCulprits FindCulprits(IReadOnlyList<Diagnostic> errors, IReadOnlySet<string> disabledStatics)
    {
        var mutants = new HashSet<int>();
        var statics = new HashSet<string>();
        foreach (var location in errors.Select(error => error.Location))
        {
            if (location.SourceTree is not { } tree)
            {
                continue;
            }

            var node = tree.GetRoot().FindNode(location.SourceSpan, getInnermostNodeForTie: true);
            Attribute(node, disabledStatics, mutants, statics);
        }

        return new RollbackCulprits(mutants, statics);
    }

    /// <summary>一つの error 位置の、最寄りの変異か有効な static 計装への帰属</summary>
    private static void Attribute(SyntaxNode node, IReadOnlySet<string> disabledStatics, HashSet<int> mutants, HashSet<string> statics)
    {
        foreach (var ancestor in node.AncestorsAndSelf())
        {
            var mutant = ancestor.GetAnnotations(SchemataRewriter.AnnotationKind).FirstOrDefault();
            if (mutant?.Data is { } data && int.TryParse(data, out var id))
            {
                mutants.Add(id);
                return;
            }

            if (StaticContextRewriter.KeyOf(ancestor) is { } key && !disabledStatics.Contains(key))
            {
                statics.Add(key);
                return;
            }
        }

        AttributeToEnclosingMember(node, disabledStatics, mutants, statics);
    }

    /// <summary>目印が見つからないときの、包含 member 内の全注入への帰属</summary>
    private static void AttributeToEnclosingMember(SyntaxNode node, IReadOnlySet<string> disabledStatics, HashSet<int> mutants, HashSet<string> statics)
    {
        var member = node.AncestorsAndSelf().FirstOrDefault(n => n is MemberDeclarationSyntax);
        if (member is null)
        {
            return;
        }

        foreach (var descendant in member.DescendantNodesAndSelf())
        {
            var mutant = descendant.GetAnnotations(SchemataRewriter.AnnotationKind).FirstOrDefault();
            if (mutant?.Data is { } data && int.TryParse(data, out var id))
            {
                mutants.Add(id);
            }

            if (StaticContextRewriter.KeyOf(descendant) is { } key && !disabledStatics.Contains(key))
            {
                statics.Add(key);
            }
        }
    }
}

/// <summary>rollback で無効化する注入箇所の一覧</summary>
/// <param name="MutantIds">無効化する変異の連番</param>
/// <param name="StaticKeys">無効化する static 計装の鍵</param>
public sealed record RollbackCulprits(IReadOnlySet<int> MutantIds, IReadOnlySet<string> StaticKeys)
{
    /// <summary>無効化できる箇所が一つもないか</summary>
    public bool IsEmpty => MutantIds.Count == 0 && StaticKeys.Count == 0;
}
