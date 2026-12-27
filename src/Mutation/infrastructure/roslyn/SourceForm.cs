using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>試す置換一つと、候補の種類ごとのその導出</summary>
/// <param name="Span">元の文書で置き換える範囲</param>
/// <param name="Text">置き換える text</param>
/// <param name="Expected">置換後に期待する構文木の根の導出</param>
internal sealed record SourceForm(TextSpan Span, string Text, Func<SyntaxNode> Expected)
{
    /// <summary>候補の種類ごとの、試す text の形と期待する構文木の列</summary>
    internal static IEnumerable<SourceForm> Forms(MutationCandidate candidate, SyntaxNode root) =>
        candidate switch
        {
            MutationCandidate.ExpressionSwap swap => ExpressionForms(
                root,
                swap.Expression,
                swap.Apply(swap.Expression)
            ),
            MutationCandidate.StatementSwap { OmitFromSourceList: true } swap =>
            [
                RemoveForm(root, swap.Statement),
            ],
            MutationCandidate.StatementSwap swap => NodeForms(
                root,
                swap.Statement,
                swap.Apply(swap.Statement)
            ),
            MutationCandidate.BodyGuard guard => [GuardForm(root, guard)],
            MutationCandidate.VoidArrowSwap swap => ArrowBody(swap.Owner) is { } body
                ? ExpressionForms(root, body, swap.Apply(body))
                : [],
        };

    /// <summary>独立した行の文は改行まで消し、同じ行のコメントや隣の文は残す</summary>
    private static SourceForm RemoveForm(SyntaxNode root, StatementSyntax statement)
    {
        var text = statement.SyntaxTree.GetText();
        var span = statement.Span;
        var first = text.Lines.GetLineFromPosition(span.Start);
        var last = text.Lines.GetLineFromPosition(span.End - 1);
        if (
            OnlyIndentation(text, first.Start, span.Start)
            && OnlyIndentation(text, span.End, last.End)
        )
        {
            span = TextSpan.FromBounds(first.Start, last.EndIncludingLineBreak);
        }
        return new SourceForm(
            span,
            "",
            () => root.RemoveNode(statement, SyntaxRemoveOptions.KeepExteriorTrivia)!
        );
    }

    /// <summary>範囲の文字が空白とタブだけかの判定</summary>
    private static bool OnlyIndentation(SourceText text, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (text[i] is not (' ' or '\t'))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>式の置換の、そのままの形と括弧で包んだ形</summary>
    private static IEnumerable<SourceForm> ExpressionForms(
        SyntaxNode root,
        ExpressionSyntax target,
        ExpressionSyntax replacement
    )
    {
        var preserved = (target, replacement) switch
        {
            (BinaryExpressionSyntax before, BinaryExpressionSyntax after) =>
                after.WithOperatorToken(after.OperatorToken.WithTriviaFrom(before.OperatorToken)),
            (AssignmentExpressionSyntax before, AssignmentExpressionSyntax after) =>
                after.WithOperatorToken(after.OperatorToken.WithTriviaFrom(before.OperatorToken)),
            _ => replacement,
        };
        return NodeForms(root, target, preserved)
            .Concat(
                NodeForms(
                    root,
                    target,
                    SyntaxFactory.ParenthesizedExpression(preserved.WithoutTrivia())
                )
            );
    }

    /// <summary>node の置換の、生成したままの空白と正規化した空白の形</summary>
    private static IEnumerable<SourceForm> NodeForms(
        SyntaxNode root,
        SyntaxNode target,
        SyntaxNode replacement
    )
    {
        var bare = replacement.WithoutTrivia();
        SyntaxNode Expected() => root.ReplaceNode(target, bare.WithTriviaFrom(target));
        yield return new SourceForm(target.Span, bare.ToFullString(), Expected);
        yield return new SourceForm(
            target.Span,
            bare.NormalizeWhitespace().ToFullString(),
            Expected
        );
    }

    /// <summary>本体の開き括弧の直後へ脱出文を挿す形</summary>
    private static SourceForm GuardForm(SyntaxNode root, MutationCandidate.BodyGuard guard)
    {
        return new SourceForm(
            new TextSpan(guard.Body.OpenBraceToken.Span.End, 0),
            " " + guard.Guard,
            () =>
                root.ReplaceNode(
                    guard.Body,
                    guard.Body.WithStatements(guard.Body.Statements.Insert(0, guard.Guard))
                )
        );
    }

    /// <summary>式本体を持つ member か lambda の本体の式。なければ不在</summary>
    private static ExpressionSyntax? ArrowBody(SyntaxNode owner) =>
        owner switch
        {
            BaseMethodDeclarationSyntax method => method.ExpressionBody?.Expression,
            LocalFunctionStatementSyntax local => local.ExpressionBody?.Expression,
            AccessorDeclarationSyntax accessor => accessor.ExpressionBody?.Expression,
            LambdaExpressionSyntax lambda => lambda.ExpressionBody,
            _ => null,
        };
}
