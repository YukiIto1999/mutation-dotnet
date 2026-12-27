using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>候補を元の文書への最小の置換として表す編集の検査</summary>
public sealed class SourceEditFacts
{
    /// <summary>二か所を変更する編集で別文書の field が未使用になる場合もビルドの拒否を拾うこと</summary>
    [Test]
    public async Task Multiple_changes_cannot_hide_an_unused_field_in_another_document()
    {
        const string source = "partial class C { int Sum() => seed + seed; }";
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var target = SchemataCompilerFacts.Target(source, root);
        var field = CSharpSyntaxTree.ParseText(
            "partial class C { private int seed = 7; }",
            target.ParseOptions
        );
        target = target with
        {
            Arguments = CSharpCommandLineParser.Default.Parse(
                ["/target:library", "/warnaserror+"],
                root,
                sdkDirectory: null
            ),
            OriginalCompilation = target.OriginalCompilation.AddSyntaxTrees(field),
        };
        var tree = target.SourceTrees.Single();
        var text = await tree.GetTextAsync();
        var first = new TextChange(
            new TextSpan(source.IndexOf("seed", StringComparison.Ordinal), 4),
            "0"
        );
        var last = new TextChange(
            new TextSpan(source.LastIndexOf("seed", StringComparison.Ordinal), 4),
            "0"
        );
        using var checker = SourceAdmission.Open(target, default);
        var routes = await checker.RouteAsync(
            [
                (tree, tree.WithChangedText(text.WithChanges(first))),
                (tree, tree.WithChangedText(text.WithChanges(first, last))),
            ],
            default
        );
        await Assert
            .That(routes)
            .IsEquivalentTo(
                [SourceRoute.Schemata, SourceRoute.Rejected],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    /// <summary>再解析で呼び出しの引数が増えた場合や、警告の抑止対象が変わった場合は、元の候補と同じ構文とはみなさないこと</summary>
    [Test]
    [Arguments("F(a)", "F(a, b)")]
    [Arguments("#pragma warning disable CS8602\nF(a)", "#pragma warning disable CS8603\nF(a)")]
    public async Task Reparsed_syntax_must_keep_argument_counts_and_compiler_directives(
        string expected,
        string reparsed
    )
    {
        var left = await CSharpSyntaxTree.ParseText(reparsed + ";").GetRootAsync();
        var right = await CSharpSyntaxTree.ParseText(expected + ";").GetRootAsync();

        await Assert.That(SourceSyntax.Matches(left, right)).IsFalse();
    }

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
    public async Task The_smallest_edit_never_splits_a_surrogate_pair(
        string original,
        string replacement,
        int offset,
        int length,
        string text
    )
    {
        var root = await CSharpSyntaxTree
            .ParseText($"class C {{ string M() => {original}; }}")
            .GetRootAsync();
        var literal = root.DescendantNodes().OfType<LiteralExpressionSyntax>().Single();
        var swap = new MutationCandidate.ExpressionSwap(
            literal,
            _ => SyntaxFactory.ParseExpression(replacement),
            "Swap",
            replacement,
            false
        );

        var patch = SourceEdits.Render(swap) is SourceRendering.Rendered rendered
            ? rendered.Patch
            : null;

        await Assert
            .That(patch)
            .IsEqualTo(new SourcePatch(literal.SpanStart + offset, length, text));
    }
}
