using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>単体のリテラル置換だけで失われる変数の使用の検査</summary>
public sealed class LiteralReadRemovalFacts
{
    /// <summary>元版では使われたローカル変数の最後の読み取りを消す編集のコンパイラによる拒否</summary>
    /// <returns>単体編集の検査の完了</returns>
    [Test]
    public async Task Ordinary_compiler_rejects_each_literal_that_removes_the_only_read()
    {
        const string source = "class C { public int M() { bool gate = true; return gate ? 1 : 2; } }";
        var (tree, model) = Snippet.Parse(source);
        var compilation = (CSharpCompilation)model.Compilation;
        compilation = compilation.WithOptions(compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));
        await Assert.That(compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
        var sourceOnly = new List<MutationCandidate>();
        var fast = CandidateCollector.Collect(await tree.GetRootAsync(), model, [new ConditionMutator()], MutationPolicy.Everything, sourceOnly);
        await Assert.That(fast.Count).IsEqualTo(0);
        await Assert.That(sourceOnly.Count).IsEqualTo(2);
        await Assert.That(sourceOnly.Any(c => c.ReplacementText == "true") && sourceOnly.Any(c => c.ReplacementText == "false")).IsTrue();
        var original = await tree.GetTextAsync();
        foreach (var candidate in sourceOnly)
        {
            var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate, tree)).Patch;
            var changed = tree.WithChangedText(original.WithChanges(new TextChange(new TextSpan(patch.Start, patch.Length), patch.Text)));
            var rejected = compilation.ReplaceSyntaxTree(tree, changed).GetDiagnostics();
            await Assert.That(rejected.Any(d => d.Id == "CS0219" && d.Severity == DiagnosticSeverity.Error)).IsTrue();
        }
    }

    /// <summary>同名の別のクエリの使用と同じ範囲変数の後続の使用の区別</summary>
    /// <returns>単体ビルドを要する候補の検査の完了</returns>
    [Test]
    public async Task Only_a_use_of_the_same_range_variable_keeps_it_live()
    {
        const string source = """
            using System.Linq;
            class C
            {
                public object M(bool[] bits) => (
                    from gate in bits select gate ? 1 : 2,
                    from gate in bits where gate select gate ? 3 : 4);
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var sourceOnly = new List<MutationCandidate>();
        var fast = CandidateCollector.Collect(await tree.GetRootAsync(), model, [new ConditionMutator()], MutationPolicy.Everything, sourceOnly);
        await Assert.That(model.Compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
        await Assert.That((sourceOnly.Count, fast.Count)).IsEqualTo((2, 2));
        await Assert.That(sourceOnly.All(c => c.ReportTarget.Parent!.ToString() == "gate ? 1 : 2")).IsTrue();
        await Assert.That(fast.All(c => c.ReportTarget.Parent!.ToString() == "gate ? 3 : 4")).IsTrue();
    }
}
