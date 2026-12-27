using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>source generator 再実行の検査</summary>
public sealed partial class GeneratorExecutionFacts
{
    private const string GeneratorSource = """
        using System.Linq;
        using Microsoft.CodeAnalysis;

        [Generator]
        public sealed class MarkerGenerator : MarkerBase, IIncrementalGenerator
        {
            public void Initialize(IncrementalGeneratorInitializationContext context)
            {
                var input = context.AnalyzerConfigOptionsProvider.Combine(context.CompilationProvider)
                    .Combine(context.AdditionalTextsProvider.Collect());
                context.RegisterSourceOutput(input, (c, item) =>
                {
                    var (options, compilation) = item.Left;
                    options.GlobalOptions.TryGetValue("build_property.RootNamespace", out var ns);
                    options.GetOptions(compilation.SyntaxTrees.First()).TryGetValue("example.name", out var name);
                    options.GetOptions(item.Right.Single()).TryGetValue("build_metadata.AdditionalFiles.Marker", out var suffix);
                    c.AddSource("marker.g.cs", $"namespace {ns}; public static class {name}{suffix} {{ }}");
                });
            }
        }
        """;

    /// <summary>worker の暗黙参照に依存しない source generator のコンパイル用メタデータ参照</summary>
    private static readonly IReadOnlyList<MetadataReference> GeneratorReferences = Snippet
        .References.Append(
            MetadataReference.CreateFromFile(typeof(ISourceGenerator).Assembly.Location)
        )
        .OfType<PortableExecutableReference>()
        .DistinctBy(reference => reference.FilePath, StringComparer.Ordinal)
        .ToArray();

    /// <summary>build property とファイル別の設定に依存する生成型の復元</summary>
    [Test]
    public async Task Generator_restores_the_type_selected_by_compiler_configuration()
    {
        var directory = Directory.CreateTempSubdirectory("generator-facts");
        try
        {
            var root = directory.FullName;
            var dependencyDll = Emit(
                root,
                "MarkerDependency",
                "public class MarkerBase { }",
                GeneratorReferences
            );
            var generatorDll = Emit(
                root,
                "MarkerGenerator",
                GeneratorSource,
                [.. GeneratorReferences, MetadataReference.CreateFromFile(dependencyDll)]
            );
            var parseOptions = CSharpParseOptions.Default;
            var additional = Path.Combine(root, "marker.txt");
            await File.WriteAllTextAsync(additional, "");
            var config = Path.Combine(root, ".globalconfig");
            await File.WriteAllTextAsync(
                config,
                $"is_global = true\nbuild_property.RootNamespace = Product\n[{additional.Replace('\\', '/')}]\nbuild_metadata.AdditionalFiles.Marker = Suffix\n"
            );
            var local = Path.Combine(root, ".editorconfig");
            await File.WriteAllTextAsync(
                local,
                "root = true\n[*.cs]\nexample.name = GeneratedMarker\n"
            );
            var arguments = CSharpCommandLineParser.Default.Parse(
                [
                    $"/analyzer:{Path.GetRelativePath(root, generatorDll)}",
                    $"/analyzer:{Path.GetRelativePath(root, dependencyDll)}",
                    $"/analyzerconfig:{config}",
                    $"/analyzerconfig:{local}",
                    $"/additionalfile:{additional}",
                    "dummy.cs",
                ],
                root,
                sdkDirectory: null
            );
            var tree = CSharpSyntaxTree.ParseText(
                "public class Handwritten { }",
                parseOptions,
                Path.Combine(root, "dummy.cs")
            );
            var compilation = CSharpCompilation.Create(
                "GeneratorTarget",
                [tree],
                Snippet.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );

            var updated = GeneratorExecution.Append(compilation, arguments, parseOptions);
            await Assert.That(updated.SyntaxTrees.Length).IsEqualTo(2);
            await Assert
                .That(updated.GetTypeByMetadataName("Product.GeneratedMarkerSuffix"))
                .IsNotNull();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>generator のない analyzer 参照ではコンパイルが変わらないこと</summary>
    [Test]
    public async Task Missing_generator_leaves_compilation_unchanged()
    {
        var directory = Directory.CreateTempSubdirectory("generator-facts");
        try
        {
            var parseOptions = CSharpParseOptions.Default;
            var arguments = CSharpCommandLineParser.Default.Parse(
                ["/analyzer:does-not-exist.dll", "dummy.cs"],
                directory.FullName,
                sdkDirectory: null
            );
            var tree = CSharpSyntaxTree.ParseText("public class Handwritten { }", parseOptions);
            var compilation = CSharpCompilation.Create(
                "GeneratorTarget",
                [tree],
                Snippet.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );
            var updated = GeneratorExecution.Append(compilation, arguments, parseOptions);
            await Assert.That(ReferenceEquals(updated, compilation)).IsTrue();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>構文上は正しい単体編集を拒む analyzer の文書別重大度と追加ファイルの照合</summary>
    [Test]
    public async Task Analyzer_error_routes_only_the_rejected_edit_to_the_sdk()
    {
        var directory = Directory.CreateTempSubdirectory("mutation-analyzer-policy");
        try
        {
            const string plugin = """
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
            var root = directory.FullName;
            var dll = Emit(root, "EditedOperator", plugin, GeneratorReferences);
            var file = Path.Combine(root, "Number.cs");
            var config = Path.Combine(root, ".editorconfig");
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
            var invocation = new CscInvocation(
                Path.Combine(root, "Number.csproj"),
                args,
                Path.Combine(root, "Number.dll")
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

    private static string Emit(
        string root,
        string name,
        string source,
        IReadOnlyList<MetadataReference> references
    )
    {
        var compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var path = Path.Combine(
            Directory.CreateDirectory(Path.Combine(root, name)).FullName,
            name + ".dll"
        );
        var emitted = compilation.Emit(path);
        if (!emitted.Success)
        {
            var errors = string.Join(
                "\n",
                emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            );
            throw new InvalidOperationException($"generator のコンパイルが失敗した:\n{errors}");
        }

        return path;
    }
}
