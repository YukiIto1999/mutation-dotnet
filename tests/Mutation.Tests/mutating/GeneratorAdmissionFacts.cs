using Microsoft.CodeAnalysis;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    private const string EditedGenerator = """
        using System.Linq;
        using Microsoft.CodeAnalysis;
        [Generator] public sealed class Gen : IIncrementalGenerator
        {
            public void Initialize(IncrementalGeneratorInitializationContext context) =>
                context.RegisterSourceOutput(context.CompilationProvider, (outcome, c) =>
                    outcome.AddSource("G.cs", "class G { public const int N = " + (c.SyntaxTrees.First().ToString().Contains(" - ") ? "2" : "1") + "; }"));
        }
        """;

    private const string EditedSuppressor = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.Diagnostics;
        [DiagnosticAnalyzer(LanguageNames.CSharp)] public sealed class Filter : DiagnosticSuppressor
        {
            private static readonly SuppressionDescriptor Rule = new("SPR1000", "CS1030", "only on unchanged addition");
            public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions => [Rule];
            public override void ReportSuppressions(SuppressionAnalysisContext c)
            {
                foreach (var d in c.ReportedDiagnostics)
                    if (!d.Location.SourceTree.ToString().Contains(" - ")) c.ReportSuppression(Suppression.Create(Rule, d));
            }
        }
        """;

    /// <summary>単体編集で生成内容が変わる場合と変わらない場合の振り分け</summary>
    [Test]
    public Task Changed_generator_output_requires_the_ordinary_edit_even_with_analyzers_skipped() =>
        CheckPolicyAsync(EditedGenerator, "/skipanalyzers+", "");

    /// <summary>単体編集で生成文書が一つ増えるとき、その編集だけを SDK で検査すること</summary>
    [Test]
    public Task Adding_a_generated_document_requires_the_ordinary_edit() =>
        CheckPolicyAsync(
            """
            using System.Linq;
            using Microsoft.CodeAnalysis;
            [Generator] public sealed class Gen : IIncrementalGenerator
            {
                public void Initialize(IncrementalGeneratorInitializationContext context) =>
                    context.RegisterSourceOutput(context.CompilationProvider, (outcome, c) =>
                    {
                        if (c.SyntaxTrees.First().ToString().Contains(" - ")) outcome.AddSource("Extra.cs", "class Extra { }");
                    });
            }
            """,
            "/skipanalyzers+",
            ""
        );

    /// <summary>同じ位置のコンパイラ診断を単体編集の意味に従って抑止する場合の振り分け</summary>
    [Test]
    public Task The_same_original_warning_is_reevaluated_by_the_suppressor_on_each_edit() =>
        CheckPolicyAsync(EditedSuppressor, "/warnaserror+", "#warning marker\n");

    private static async Task CheckPolicyAsync(string plugin, string option, string prefix)
    {
        var directory = Directory.CreateTempSubdirectory("mutation-edited-policy");
        try
        {
            var root = directory.FullName;
            var dll = Emit(root, "Plugin", plugin, GeneratorReferences);
            var file = Path.Combine(root, "Number.cs");
            await File.WriteAllTextAsync(
                file,
                prefix
                    + "public class Number { public int One(int n) => n + 1; public int Two(int n) => n * 2; }"
            );
            var args = new List<string>
            {
                "/target:library",
                "/out:Number.dll",
                option,
                $"/analyzer:{dll}",
                file,
            };
            args.AddRange(
                Snippet
                    .References.OfType<PortableExecutableReference>()
                    .Select(r => $"/reference:{r.FilePath}")
            );
            var target = TargetCompilationLoader.Load(
                new CscInvocation(
                    Path.Combine(root, "Number.csproj"),
                    args,
                    Path.Combine(root, "Number.dll")
                )
            );
            var policy = new MutationPolicy(
                MutationScope.FromPatterns([]),
                null,
                new HashSet<string>(),
                new HashSet<string>()
            )
            {
                Operators = ["BinaryOperatorMutator"],
            };
            var result = await MutationNumbering.CollectAsync(target, policy);
            await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
            await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["n * 2"]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
