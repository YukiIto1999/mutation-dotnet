using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>報告に載せる位置と断片を持つ基準経路の候補へ Roslyn の候補を写す規則の検査</summary>
public sealed class ReferenceMutantsFacts
{
    /// <summary>三行目の `1 + 2` を変異させる文書</summary>
    private const string Source = "class C\n{\n    int F() => 1 + 2;\n}\n";

    /// <summary>定数と型名を省いた生成式は注入しない理由と単体編集の両方を報告すること</summary>
    [Test]
    public async Task Reference_preserves_source_only_edits_and_their_exclusions()
    {
        const string source = """
            class C
            {
                public int A, B;
                const bool Enabled = true;
                bool Check() => false;
                C Copy(C other)
                {
                    C result = new() { A = other.A, B = other.B };
                    return result;
                }
            }
            """;
        var reports = await ReportsAsync(
            source,
            [nameof(CopyOmissionMutator), nameof(LiteralMutator)]
        );
        await Assert
            .That(reports.Single(m => m.Original == "true").SchemataExclusion)
            .IsEqualTo("forbidden-context");
        await Assert.That(reports.Single(m => m.Original == "false").SchemataExclusion).IsNull();
        var copies = reports.Where(m => m.SchemataExclusion == "target-typed-construction");
        await Assert
            .That(copies.Select(m => m.Original))
            .IsEquivalentTo(["A = other.A", "B = other.B"]);
        var edit = copies.Single(m => m.Original == "A = other.A").Edit.Patch!;
        await Assert
            .That(source[..edit.Start] + edit.Text + source[(edit.Start + edit.Length)..])
            .IsEqualTo(source.Replace("A = other.A, ", "", StringComparison.Ordinal));
    }

    /// <summary>条件を置換すると対応する #if だけが消える場合は適用できない編集の代わりに理由を報告すること</summary>
    [Test]
    public async Task Reference_does_not_offer_a_patch_that_orphans_a_directive()
    {
        const string source = """
            #define FEATURE
            class C
            {
                int M(bool a, bool b)
                {
                    if (a
            #if FEATURE
                        && b
            #endif
                    ) return 1;
                    return 0;
                }
            }
            """;
        var reports = await ReportsAsync(source, [nameof(ConditionMutator)]);
        var report = reports.Single(m => m.Replacement == "false");
        await Assert.That(report.Key).IsNull();
        await Assert
            .That(report.Edit)
            .IsEqualTo(new ReferenceEdit(null, "no-source-form-reparses-to-the-replacement"));
    }

    /// <summary>保存した文書の演算子ごとの基準経路の報告</summary>
    private static async Task<ReferenceMutant[]> ReportsAsync(string source, string[] operators)
    {
        var directory = Directory.CreateTempSubdirectory("reference-candidates");
        try
        {
            var target = SchemataCompilerFacts.Target(source, directory.FullName);
            var path = target.SourceTrees.Single().FilePath;
            await File.WriteAllTextAsync(path, source);
            var candidates = ReferenceCandidates.Enumerate(
                target,
                new HashSet<string> { path },
                directory.FullName,
                operators
            );
            return [.. candidates.Select(ReferenceMutants.ToMutant)];
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>置換の位置は元の文書の 1 始まりの行と桁で示し挿入した text の範囲は変異後の文書の行と桁で示すこと</summary>
    /// <param name="inserted">`1 + 2` に替えて挿入する text</param>
    /// <param name="endLine">変異後の文書で挿入した text が終わる行</param>
    /// <param name="endColumn">変異後の文書で挿入した text の直後の桁</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("1 - 2", 3, 21)]
    [Arguments("1", 3, 17)]
    [Arguments("M(\n    x)", 4, 7)]
    [Arguments("a\nb\ncc", 5, 3)]
    public async Task A_patch_reports_original_and_mutated_spans_in_one_based_lines(
        string inserted,
        int endLine,
        int endColumn
    )
    {
        var (candidate, expression) = Candidate(
            inserted,
            start => new SourceRendering.Rendered(new SourcePatch(start, 5, inserted))
        );

        var mutant = ReferenceMutants.ToMutant(candidate);

        await Assert.That(mutant.Span).IsEqualTo(new SourceSpan(3, 16, 3, 21));
        await Assert.That(mutant.Original).IsEqualTo(expression);
        await Assert
            .That(mutant.DocumentPath)
            .IsEqualTo(Path.GetFullPath(candidate.Document.Tree.FilePath));
        await Assert.That(mutant.Edit.Patch!.OriginalSpan).IsEqualTo(new SourceSpan(3, 16, 3, 21));
        await Assert
            .That(mutant.Edit.Patch.MutatedSpan)
            .IsEqualTo(new SourceSpan(3, 16, endLine, endColumn));
    }

    /// <summary>
    /// 報告に載せる変異後の断片を 200 文字で切ること
    /// 表せない候補は理由だけを持つこと
    /// </summary>
    /// <param name="length">変異後の断片の文字数</param>
    /// <param name="reported">報告に載る文字数</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(200, 200)]
    [Arguments(201, 200)]
    public async Task The_replacement_fragment_is_cut_at_the_limit(int length, int reported)
    {
        var (candidate, _) = Candidate(
            new string('x', length),
            _ => new SourceRendering.Unrepresentable("trivia")
        );

        var mutant = ReferenceMutants.ToMutant(candidate);

        await Assert.That(mutant.Replacement).IsEqualTo(new string('x', reported));
        await Assert.That(mutant.Edit).IsEqualTo(new ReferenceEdit(null, "trivia"));
    }

    /// <summary>`1 + 2` を報告の対象にした候補とその式の text</summary>
    /// <param name="replacement">報告に載せる変異後の断片</param>
    /// <param name="rendering">式の開始位置からの単体の source 編集</param>
    /// <returns>候補と式の text</returns>
    private static (ReferenceCandidate Candidate, string Expression) Candidate(
        string replacement,
        Func<int, SourceRendering> rendering
    )
    {
        var tree = CSharpSyntaxTree.ParseText(
            Source,
            path: Path.Combine(Path.GetTempPath(), "reference-mutants", "C.cs")
        );
        var expression = tree.GetRoot().DescendantNodes().OfType<BinaryExpressionSyntax>().Single();
        var swap = new MutationCandidate.ExpressionSwap(
            expression,
            e => e,
            "BinaryOperatorMutator",
            replacement,
            false
        );
        var candidate = new ReferenceCandidate(
            swap,
            new SourceDocument(tree, "C.cs", null),
            null,
            rendering(expression.SpanStart)
        );
        return (candidate, expression.ToString());
    }
}
