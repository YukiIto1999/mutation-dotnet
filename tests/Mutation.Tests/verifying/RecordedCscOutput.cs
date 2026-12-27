using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Tests;

/// <summary>記録された csc の引数を解釈した compilation から、csc と同じ設定で書く出力</summary>
internal static class RecordedCscOutput
{
    /// <summary>csc の引数一つ分の compile と出力</summary>
    /// <param name="directory">csc を起動した directory</param>
    /// <param name="arguments">csc の引数</param>
    internal static void Compile(string directory, IReadOnlyList<string> arguments)
    {
        var parsed = CSharpCommandLineParser.Default.Parse(
            arguments,
            directory,
            sdkDirectory: null
        );
        var trees = parsed.SourceFiles.Select(file =>
            CSharpSyntaxTree.ParseText(
                SourceText.From(
                    File.ReadAllText(file.Path),
                    parsed.Encoding,
                    parsed.ChecksumAlgorithm
                ),
                parsed.ParseOptions,
                file.Path
            )
        );
        var references = parsed.MetadataReferences.Select(reference =>
            MetadataReference.CreateFromFile(reference.Reference, reference.Properties)
        );
        var compilation = CSharpCompilation.Create(
            parsed.CompilationName,
            trees,
            references,
            parsed.CompilationOptions
        );
        using var assembly = File.Create(
            Path.Combine(parsed.OutputDirectory, parsed.OutputFileName!)
        );
        using var reference = File.Create(parsed.OutputRefFilePath!);
        using var win32 = compilation.CreateDefaultWin32Resources(
            versionResource: true,
            parsed.NoWin32Manifest,
            manifestContents: null,
            iconInIcoFormat: null
        );
        var result = compilation.Emit(
            assembly,
            win32Resources: win32,
            manifestResources: parsed.ManifestResources,
            options: parsed
                .EmitOptions.WithOutputNameOverride(parsed.OutputFileName!)
                .WithIncludePrivateMembers(false),
            metadataPEStream: reference
        );
        if (!result.Success)
        {
            throw new InvalidOperationException(
                string.Join(
                    Environment.NewLine,
                    result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                )
            );
        }
    }
}
