using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>候補を元の文書への最小の置換として表す編集の検査</summary>
public sealed class SourceEditFacts
{
    /// <summary>置換の前後の共通部分を除くとき、代理対の片方だけを残す位置で切らないこと</summary>
    /// <param name="original">元の文字列 literal</param>
    /// <param name="replacement">置き換えた文字列 literal</param>
    /// <param name="offset">literal の先頭からの置換の開始位置</param>
    /// <param name="length">置き換える長さ</param>
    /// <param name="text">挿入する text</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("\"ab\"", "\"ac\"", 2, 1, "c")]
    [Arguments("\"ab\"", "\"abab\"", 3, 0, "ab")]
    [Arguments("\"\U0001F600\"", "\"\U0001F601\"", 1, 2, "\U0001F601")]
    [Arguments("\"\U0001F600\"", "\"\U0001FA00\"", 1, 2, "\U0001FA00")]
    public async Task The_smallest_edit_never_splits_a_surrogate_pair(string original, string replacement, int offset, int length, string text)
    {
        var root = await CSharpSyntaxTree.ParseText($"class C {{ string M() => {original}; }}").GetRootAsync();
        var literal = root.DescendantNodes().OfType<LiteralExpressionSyntax>().Single();
        var swap = new MutationCandidate.ExpressionSwap(literal, _ => SyntaxFactory.ParseExpression(replacement), "Swap", replacement, false);

        var patch = SourceEdits.Render(swap) is SourceRendering.Rendered rendered ? rendered.Patch : null;

        await Assert.That(patch).IsEqualTo(new SourcePatch(literal.SpanStart + offset, length, text));
    }
}
