using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体変異を元の文書へ直接当てる最小の text 置換</summary>
/// <param name="Start">元の文書での置換の開始位置(UTF-16)</param>
/// <param name="Length">元の文書で置き換える長さ(UTF-16)</param>
/// <param name="Text">挿入する text</param>
public sealed record SourcePatch(int Start, int Length, string Text)
{
    /// <summary>元の文書での置換の終了位置(UTF-16、排他)</summary>
    public int End => Start + Length;

    /// <summary>変異後の文書での挿入した text の終了位置(UTF-16、排他)</summary>
    public int MutatedEnd => Start + Text.Length;

    /// <summary>置換の位置と挿入 text の SHA-256 の 16 進小文字</summary>
    public string Sha256 =>
        Convert.ToHexStringLower(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{Start}:{Length}\n{Text}"))
            )
        );
}

/// <summary>候補を単体の source 編集として表した結果</summary>
[Closed]
public abstract record SourceRendering
{
    /// <summary>列挙した派生以外の結果を塞ぐ基底の構築</summary>
    private SourceRendering()
    {
    }

    /// <summary>候補と同じ構文木を再解析で得られる編集</summary>
    /// <param name="Patch">元の文書への最小の置換</param>
    public sealed record Rendered(SourcePatch Patch) : SourceRendering;

    /// <summary>候補と同じ構文木になる text を作れなかった</summary>
    /// <param name="Reason">作れなかった理由</param>
    public sealed record Unrepresentable(string Reason) : SourceRendering;
}

/// <summary>Roslyn の変異候補から、同じ置換を元の文書へ当てる source 編集の導出</summary>
/// <remarks>
/// 単体置換を適用した構文木と text を再解析した木を照合する。文リストからの削除は schemata の空分岐と区別し、
/// 式は schemata と同じ括弧を補った形も試す
/// </remarks>
public static class SourceEdits
{
    /// <summary>候補一件の、単体変異として元の文書へ当てる編集の導出</summary>
    /// <param name="candidate">演算子が生成した、文脈への正規化の前の候補</param>
    /// <param name="tree">候補の対象 node を含む構文木</param>
    /// <returns>編集か、表せなかった理由</returns>
    public static SourceRendering Render(MutationCandidate candidate, SyntaxTree tree) => Render(candidate, tree, out _);

    /// <summary>単体編集とその編集を再解析した構文木の取得</summary>
    /// <param name="candidate">正規化前の候補</param>
    /// <param name="tree">元の文書</param>
    /// <param name="edited">単体編集を忠実に表せた場合の構文木</param>
    /// <returns>文書への編集か表せなかった理由</returns>
    internal static SourceRendering Render(MutationCandidate candidate, SyntaxTree tree, out SyntaxTree? edited)
    {
        edited = null;
        if (candidate.Target.SyntaxTree != tree)
        {
            return new SourceRendering.Unrepresentable("target-outside-document");
        }

        var root = tree.GetRoot();
        var text = tree.GetText();
        foreach (var form in Forms(candidate, root))
        {
            var reparsed = tree.WithChangedText(text.WithChanges(new TextChange(form.Span, form.Text)));
            if (Faithful(root, reparsed.GetRoot(), form.Expected()))
            {
                edited = reparsed;
                return new SourceRendering.Rendered(Minimal(text, form.Span, form.Text));
            }
        }

        return new SourceRendering.Unrepresentable("no-source-form-reparses-to-the-replacement");
    }

    /// <summary>候補の種類ごとの、試す text の形と期待する構文木の列</summary>
    private static IEnumerable<SourceForm> Forms(MutationCandidate candidate, SyntaxNode root) =>
        candidate switch
        {
            MutationCandidate.ExpressionSwap swap => ExpressionForms(root, swap.Expression, swap.Apply(swap.Expression)),
            MutationCandidate.StatementSwap { OmitFromSourceList: true } swap => [RemoveForm(root, swap.Statement)],
            MutationCandidate.StatementSwap swap => NodeForms(root, swap.Statement, swap.Apply(swap.Statement)),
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
        if (OnlyIndentation(text, first.Start, span.Start) && OnlyIndentation(text, span.End, last.End))
        {
            span = TextSpan.FromBounds(first.Start, last.EndIncludingLineBreak);
        }
        return new SourceForm(span, "", () => root.RemoveNode(statement, SyntaxRemoveOptions.KeepExteriorTrivia)!);
    }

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
    private static IEnumerable<SourceForm> ExpressionForms(SyntaxNode root, ExpressionSyntax target, ExpressionSyntax replacement)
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
            .Concat(NodeForms(root, target, SyntaxFactory.ParenthesizedExpression(preserved.WithoutTrivia())));
    }

    /// <summary>node の置換の、生成したままの空白と正規化した空白の形</summary>
    private static IEnumerable<SourceForm> NodeForms(SyntaxNode root, SyntaxNode target, SyntaxNode replacement)
    {
        var bare = replacement.WithoutTrivia();
        SyntaxNode Expected() => root.ReplaceNode(target, bare.WithTriviaFrom(target));
        yield return new SourceForm(target.Span, bare.ToFullString(), Expected);
        yield return new SourceForm(target.Span, bare.NormalizeWhitespace().ToFullString(), Expected);
    }

    /// <summary>本体の開き括弧の直後へ脱出文を挿す形</summary>
    private static SourceForm GuardForm(SyntaxNode root, MutationCandidate.BodyGuard guard)
    {
        var statement = guard.Guard.WithoutTrivia();
        return new SourceForm(
            new TextSpan(guard.Body.OpenBraceToken.Span.End, 0),
            " " + statement.NormalizeWhitespace().ToFullString(),
            () => root.ReplaceNode(guard.Body, guard.Body.WithStatements(guard.Body.Statements.Insert(0, statement)))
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

    /// <summary>再解析した構文木が期待する構文木と等価で、構文の誤りを増やしていないかの判定</summary>
    private static bool Faithful(SyntaxNode original, SyntaxNode reparsed, SyntaxNode expected)
    {
        if (!SourceSyntax.Matches(reparsed, expected))
        {
            return false;
        }

        if (!reparsed.ContainsDiagnostics)
        {
            return true;
        }

        return original.ContainsDiagnostics
            && reparsed.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error)
                <= original.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>置換範囲と挿入 text の共通の前後を除いた最小の置換</summary>
    private static SourcePatch Minimal(SourceText text, TextSpan span, string insert)
    {
        var original = text.ToString(span);
        var limit = Math.Min(original.Length, insert.Length);
        var prefix = 0;
        while (prefix < limit && original[prefix] == insert[prefix])
        {
            prefix++;
        }

        if (prefix > 0 && char.IsHighSurrogate(original[prefix - 1]))
        {
            prefix--;
        }

        var suffix = 0;
        while (suffix < limit - prefix && original[^(suffix + 1)] == insert[^(suffix + 1)])
        {
            suffix++;
        }

        if (suffix > 0 && char.IsLowSurrogate(original[^suffix]))
        {
            suffix--;
        }

        return new SourcePatch(
            span.Start + prefix,
            original.Length - prefix - suffix,
            insert[prefix..(insert.Length - suffix)]
        );
    }

    /// <summary>試す置換一つ</summary>
    /// <param name="Span">元の文書で置き換える範囲</param>
    /// <param name="Text">置き換える text</param>
    /// <param name="Expected">置換後に期待する構文木の根の導出</param>
    private sealed record SourceForm(TextSpan Span, string Text, Func<SyntaxNode> Expected);
}
