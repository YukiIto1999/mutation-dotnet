using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>Roslyn の候補を、報告に載せる位置と断片を持つ基準経路の候補へ写す規則の検査</summary>
public sealed class ReferenceMutantsFacts
{
    /// <summary>三行目の `1 + 2` を変異させる文書</summary>
    private const string Source = "class C\n{\n    int F() => 1 + 2;\n}\n";

    /// <summary>置換の位置を元の文書の 1 始まりの行と桁で、挿入した text の範囲を変異後の文書の行と桁で示すこと</summary>
    /// <param name="inserted">`1 + 2` に替えて挿入する text</param>
    /// <param name="endLine">変異後の文書で挿入した text が終わる行</param>
    /// <param name="endColumn">変異後の文書で挿入した text の直後の桁</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("1 - 2", 3, 21)]
    [Arguments("1", 3, 17)]
    [Arguments("M(\n    x)", 4, 7)]
    [Arguments("a\nb\ncc", 5, 3)]
    public async Task A_patch_reports_original_and_mutated_spans_in_one_based_lines(string inserted, int endLine, int endColumn)
    {
        var (candidate, expression) = Candidate(inserted, start => new SourceRendering.Rendered(new SourcePatch(start, 5, inserted)));

        var mutant = ReferenceMutants.ToMutant(candidate);

        await Assert.That(mutant.Span).IsEqualTo(new SourceSpan(3, 16, 3, 21));
        await Assert.That(mutant.Original).IsEqualTo(expression);
        await Assert.That(mutant.DocumentPath).IsEqualTo(Path.GetFullPath(candidate.Document.Tree.FilePath));
        await Assert.That(mutant.Edit.Patch!.OriginalSpan).IsEqualTo(new SourceSpan(3, 16, 3, 21));
        await Assert.That(mutant.Edit.Patch.MutatedSpan).IsEqualTo(new SourceSpan(3, 16, endLine, endColumn));
    }

    /// <summary>報告に載せる変異後の断片を 200 文字で切り、表せない候補は理由だけを持つこと</summary>
    /// <param name="length">変異後の断片の文字数</param>
    /// <param name="reported">報告に載る文字数</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(200, 200)]
    [Arguments(201, 200)]
    public async Task The_replacement_fragment_is_cut_at_the_limit(int length, int reported)
    {
        var (candidate, _) = Candidate(new string('x', length), _ => new SourceRendering.Unrepresentable("trivia"));

        var mutant = ReferenceMutants.ToMutant(candidate);

        await Assert.That(mutant.Replacement).IsEqualTo(new string('x', reported));
        await Assert.That(mutant.Edit).IsEqualTo(new ReferenceEdit(null, "trivia"));
    }

    /// <summary>`1 + 2` を報告の対象にした候補と、その式の text</summary>
    /// <param name="replacement">報告に載せる変異後の断片</param>
    /// <param name="rendering">式の開始位置からの、単体の source 編集</param>
    /// <returns>候補と式の text</returns>
    private static (ReferenceCandidate Candidate, string Expression) Candidate(string replacement, Func<int, SourceRendering> rendering)
    {
        var tree = CSharpSyntaxTree.ParseText(Source, path: Path.Combine(Path.GetTempPath(), "reference-mutants", "C.cs"));
        var expression = tree.GetRoot().DescendantNodes().OfType<BinaryExpressionSyntax>().Single();
        var swap = new MutationCandidate.ExpressionSwap(expression, e => e, "BinaryOperatorMutator", replacement, false);
        var candidate = new ReferenceCandidate(swap, new SourceDocument(tree, "C.cs", null), null, rendering(expression.SpanStart));
        return (candidate, expression.ToString());
    }
}
