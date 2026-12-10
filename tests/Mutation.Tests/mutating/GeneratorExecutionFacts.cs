using Mutation.Infrastructure.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using TUnit.Core;

namespace Mutation.Tests;

/// <summary>source generator 再実行の検査</summary>
public sealed class GeneratorExecutionFacts
{
    private const string GeneratorSource = """
        using Microsoft.CodeAnalysis;

        [Generator]
        public sealed class MarkerGenerator : IIncrementalGenerator
        {
            public void Initialize(IncrementalGeneratorInitializationContext context) =>
                context.RegisterPostInitializationOutput(c =>
                    c.AddSource("marker.g.cs", "public static class GeneratedMarker { }")
                );
        }
        """;

    /// <summary>worker の暗黙参照に依存しない source generator のコンパイル用メタデータ参照</summary>
    private static readonly IReadOnlyList<MetadataReference> GeneratorReferences = Snippet
        .References.Append(MetadataReference.CreateFromFile(typeof(ISourceGenerator).Assembly.Location))
        .OfType<PortableExecutableReference>()
        .DistinctBy(reference => reference.FilePath, StringComparer.Ordinal)
        .ToArray();

    /// <summary>analyzer 参照の generator が生成コードをコンパイルへ足すこと</summary>
    [Test]
    public async Task Generator_output_is_appended()
    {
        var directory = Directory.CreateTempSubdirectory("generator-facts");
        try
        {
            var generatorDll = EmitGenerator(directory.FullName);
            var parseOptions = CSharpParseOptions.Default;
            var arguments = CSharpCommandLineParser.Default.Parse(
                [$"/analyzer:{generatorDll}", "dummy.cs"],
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
            await Assert.That(updated.SyntaxTrees.Length).IsEqualTo(2);
            await Assert.That(updated.GetTypeByMetadataName("GeneratedMarker")).IsNotNull();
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
