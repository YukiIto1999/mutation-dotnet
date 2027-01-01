using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>pattern の変異を schemata へ織り込む置換単位とその単位が自ら持つ pattern の位置付け</summary>
internal static class PatternSites
{
    /// <summary>
    /// pattern を含む置換単位の取り出し
    /// 置換単位は is 式・switch 式・switch 文のいずれか
    /// </summary>
    /// <param name="pattern">変異元の pattern</param>
    /// <returns>置換単位(どれにも属さなければ不在)</returns>
    internal static SyntaxNode? Context(PatternSyntax pattern)
    {
        var owner = pattern
            .Ancestors()
            .FirstOrDefault(node =>
                node
                    is IsPatternExpressionSyntax
                        or SwitchExpressionArmSyntax
                        or CasePatternSwitchLabelSyntax
            );
        return owner switch
        {
            IsPatternExpressionSyntax expression => expression,
            SwitchExpressionArmSyntax arm => arm.Parent as SwitchExpressionSyntax,
            CasePatternSwitchLabelSyntax label => label.Parent?.Parent as SwitchStatementSyntax,
            _ => null,
        };
    }

    /// <summary>置換単位が自ら持つ pattern の内側の T の文書順の列</summary>
    /// <remarks>
    /// switch の分岐本体と when 句を数えない形
    /// schemata が分岐本体の変異を複製しても位置がずれない形
    /// </remarks>
    /// <param name="context">置換単位</param>
    /// <returns>文書順の T の列</returns>
    internal static IEnumerable<T> Own<T>(SyntaxNode context)
        where T : PatternSyntax =>
        OwnPatterns(context).SelectMany(pattern => pattern.DescendantNodesAndSelf().OfType<T>());

    /// <summary>置換単位の中での pattern の位置</summary>
    /// <param name="context">置換単位</param>
    /// <param name="pattern">位置を求める pattern</param>
    /// <returns>文書順の位置(置換単位が自ら持たなければ -1)</returns>
    internal static int IndexOf<T>(SyntaxNode context, T pattern)
        where T : PatternSyntax
    {
        var index = 0;
        foreach (var current in Own<T>(context))
        {
            if (current == pattern)
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    /// <summary>指定位置の pattern だけを書き換えて行う置換単位の再構築</summary>
    /// <param name="context">元か訪問済みの置換単位</param>
    /// <param name="index">書き換える pattern の位置</param>
    /// <param name="rewrite">pattern から置換後の pattern を作る変換</param>
    /// <returns>書き換えた置換単位</returns>
    internal static SyntaxNode Rewrite<T>(
        SyntaxNode context,
        int index,
        Func<T, PatternSyntax> rewrite
    )
        where T : PatternSyntax
    {
        var current = Own<T>(context).ElementAt(index);
        return context.ReplaceNode(current, rewrite(current));
    }

    /// <summary>置換単位の種類に応じた式か文の候補の生成</summary>
    /// <param name="context">置換単位</param>
    /// <param name="rebuild">置換単位から変異後の置換単位を作る変換</param>
    /// <param name="operatorName">候補を生成した演算子の名前</param>
    /// <param name="replacementText">報告に載せる変異後のコード断片</param>
    /// <param name="reportTarget">報告上の位置と元コードに使う pattern</param>
    /// <returns>式か文の候補(どちらでもなければ不在)</returns>
    internal static MutationCandidate? Candidate(
        SyntaxNode context,
        Func<SyntaxNode, SyntaxNode> rebuild,
        string operatorName,
        string replacementText,
        SyntaxNode reportTarget
    )
    {
        var inStatic = MutationContexts.IsStaticContext(context);
        return context switch
        {
            ExpressionSyntax expression => new MutationCandidate.ExpressionSwap(
                expression,
                visited => (ExpressionSyntax)rebuild(visited),
                operatorName,
                replacementText,
                inStatic
            )
            {
                ReportTarget = reportTarget,
            },
            StatementSyntax statement => new MutationCandidate.StatementSwap(
                statement,
                visited => (StatementSyntax)rebuild(visited),
                operatorName,
                replacementText,
                inStatic
            )
            {
                ReportTarget = reportTarget,
            },
            _ => null,
        };
    }

    /// <summary>置換単位が自ら持つ pattern の列</summary>
    private static IEnumerable<PatternSyntax> OwnPatterns(SyntaxNode context) =>
        context switch
        {
            IsPatternExpressionSyntax expression => [expression.Pattern],
            SwitchExpressionSyntax expression => expression.Arms.Select(arm => arm.Pattern),
            SwitchStatementSyntax statement => statement
                .Sections.SelectMany(section => section.Labels)
                .OfType<CasePatternSwitchLabelSyntax>()
                .Select(label => label.Pattern),
            _ => [],
        };
}
