using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Tests;

public sealed partial class CompilerProbeAnalysisFacts
{
    /// <summary>この process が読み込める assembly のうち、名前を挙げたもの</summary>
    /// <param name="names">assembly の file 名</param>
    private static IEnumerable<string> Platform(params string[] names) =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => names.Contains(Path.GetFileName(path), StringComparer.Ordinal));

    /// <summary>検査用の analyzer と抑止器の assembly の書き出し</summary>
    /// <param name="path">書き出す path</param>
    private static void EmitAnalyzers(string path)
    {
        var references = Platform(
                "System.Runtime.dll",
                "System.Private.CoreLib.dll",
                "netstandard.dll",
                "System.Collections.dll",
                "System.Collections.Concurrent.dll",
                "System.Linq.dll"
            )
            .Append(typeof(DiagnosticDescriptor).Assembly.Location)
            .Append(typeof(CSharpSyntaxNode).Assembly.Location)
            .Append(typeof(ImmutableArray).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .GroupBy(Path.GetFileName, StringComparer.Ordinal)
            .Select(group => MetadataReference.CreateFromFile(group.First()));
        var compilation = CSharpCompilation.Create(
            "SampleAnalyzers",
            [CSharpSyntaxTree.ParseText(Analyzers)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var result = compilation.Emit(path);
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
