using Mutation.Infrastructure.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using TUnit.Core;

namespace Mutation.Tests;

/// <summary>source generator 再実行の検査</summary>
public sealed class GeneratorExecutionFacts
{
    private const string GeneratorSource = """
        using System.Linq;
        using Microsoft.CodeAnalysis;

        [Generator]
        public sealed class MarkerGenerator : IIncrementalGenerator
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
        .References.Append(MetadataReference.CreateFromFile(typeof(ISourceGenerator).Assembly.Location))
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
            var generatorDll = EmitGenerator(root);
            var parseOptions = CSharpParseOptions.Default;
            var additional = Path.Combine(root, "marker.txt");
            await File.WriteAllTextAsync(additional, "");
            var config = Path.Combine(root, ".globalconfig");
            await File.WriteAllTextAsync(config, $"is_global = true\nbuild_property.RootNamespace = Product\n[{additional.Replace('\\', '/')}]\nbuild_metadata.AdditionalFiles.Marker = Suffix\n");
            var local = Path.Combine(root, ".editorconfig");
            await File.WriteAllTextAsync(local, "root = true\n[*.cs]\nexample.name = GeneratedMarker\n");
            var arguments = CSharpCommandLineParser.Default.Parse(
                [$"/analyzer:{generatorDll}", $"/analyzerconfig:{config}", $"/analyzerconfig:{local}", $"/additionalfile:{additional}", "dummy.cs"],
                root, sdkDirectory: null);
            var tree = CSharpSyntaxTree.ParseText("public class Handwritten { }", parseOptions, Path.Combine(root, "dummy.cs"));
            var compilation = CSharpCompilation.Create("GeneratorTarget", [tree], Snippet.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var updated = GeneratorExecution.Append(compilation, arguments, parseOptions);
            await Assert.That(updated.GetTypeByMetadataName("Product.GeneratedMarkerSuffix")).IsNotNull();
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
        var parseOptions = CSharpParseOptions.Default;
        var arguments = CSharpCommandLineParser.Default.Parse(
            ["/analyzer:does-not-exist.dll", "dummy.cs"],
            Directory.CreateTempSubdirectory("generator-facts").FullName,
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

    private static string EmitGenerator(string directory)
    {
        var compilation = CSharpCompilation.Create(
            "MarkerGenerator",
            [CSharpSyntaxTree.ParseText(GeneratorSource)],
            GeneratorReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var path = Path.Combine(directory, "MarkerGenerator.dll");
        var emitted = compilation.Emit(path);
        if (!emitted.Success)
        {
            var errors = string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            throw new InvalidOperationException($"generator のコンパイルが失敗した:\n{errors}");
        }

        return path;
    }
}
