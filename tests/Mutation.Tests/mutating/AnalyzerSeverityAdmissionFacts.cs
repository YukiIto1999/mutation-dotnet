using Microsoft.CodeAnalysis;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>追加ファイルが subtract のとき減算を含む文書を Warning で報告する analyzer</summary>
    private const string EditedOperatorRule = """
        using System.Collections.Immutable;
        using System.Linq;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.Diagnostics;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Rule : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Descriptor = new("EDIT1001", "operator", "subtraction", "Edit",
                DiagnosticSeverity.Warning, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];
            public override void Initialize(AnalysisContext c)
            {
                c.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
                c.RegisterSyntaxTreeAction(t =>
                {
                    if (t.Options.AdditionalFiles.Single().GetText(t.CancellationToken).ToString() == "subtract"
                        && t.Tree.GetText().ToString().Contains(" - "))
                        t.ReportDiagnostic(Diagnostic.Create(Descriptor, t.Tree.GetRoot().GetLocation()));
                });
            }
        }
        """;

    /// <summary>構文上は正しい単体編集を拒む analyzer の文書別重大度と追加ファイルの照合</summary>
    [Test]
    public async Task Analyzer_error_routes_only_the_rejected_edit_to_the_sdk()
    {
        var directory = Directory.CreateTempSubdirectory("mutation-analyzer-policy");
        try
        {
            var root = directory.FullName;
            var config = Path.Combine(root, ".editorconfig");
            var invocation = await EditedOperatorInvocationAsync(root, config);
            var policy = new MutationPolicy(
                MutationScope.FromPatterns([]),
                null,
                new HashSet<string>(),
                new HashSet<string>()
            )
            {
                Operators = ["BinaryOperatorMutator"],
            };
            await File.WriteAllTextAsync(
                config,
                "root = true\n[*.cs]\ndotnet_diagnostic.EDIT1001.severity = warning\n"
            );
            var allowed = await MutationNumbering.CollectAsync(
                TargetCompilationLoader.Load(invocation),
                policy
            );
            var key = allowed.Mutants.Single().ReferenceKey;
            await Assert.That(key).IsNotNull();
            await File.WriteAllTextAsync(
                config,
                "root = true\n[*.cs]\ndotnet_diagnostic.EDIT1001.severity = error\n"
            );
            var refused = await MutationNumbering.CollectAsync(
                TargetCompilationLoader.Load(invocation),
                policy
            );
            await Assert.That(refused.SourceOnly.Single().ReferenceKey).IsEqualTo(key);
            await Assert.That(refused.Mutants).IsEmpty();
            await File.WriteAllTextAsync(
                config,
                "root = true\n[*.cs]\ngenerated_code = true\ndotnet_diagnostic.EDIT1001.severity = error\n"
            );
            var generated = await MutationNumbering.CollectAsync(
                TargetCompilationLoader.Load(invocation),
                policy
            );
            await Assert.That(generated.Mutants.Single().ReferenceKey).IsEqualTo(key);
            await Assert.That(generated.SourceOnly).IsEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>追加ファイルが subtract のときに報告する analyzer と文書別の設定を使って減算を含む文書を compile する csc の起動</summary>
    /// <param name="root">analyzer と文書と追加ファイルを置く directory</param>
    /// <param name="config">文書別の重大度を書く .editorconfig の path</param>
    /// <returns>Number.csproj の compile の起動</returns>
    private static async Task<CscInvocation> EditedOperatorInvocationAsync(
        string root,
        string config
    )
    {
        var dll = Emit(root, "EditedOperator", EditedOperatorRule, GeneratorReferences);
        var file = Path.Combine(root, "Number.cs");
        var additional = Path.Combine(root, "operation.txt");
        await File.WriteAllTextAsync(
            file,
            "public class Number { public int Apply(int n) => n + 1; }"
        );
        await File.WriteAllTextAsync(additional, "subtract");
        var args = new List<string>
        {
            "/target:library",
            "/out:Number.dll",
            $"/analyzer:{dll}",
            $"/analyzerconfig:{config}",
            $"/additionalfile:{additional}",
            file,
        };
        args.AddRange(
            Snippet
                .References.OfType<PortableExecutableReference>()
                .Select(r => $"/reference:{r.FilePath}")
        );
        return new CscInvocation(
            Path.Combine(root, "Number.csproj"),
            args,
            Path.Combine(root, "Number.dll")
        );
    }
}
