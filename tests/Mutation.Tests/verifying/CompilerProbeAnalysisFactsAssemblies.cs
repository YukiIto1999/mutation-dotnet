using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Tests;

public sealed partial class CompilerProbeAnalysisFacts
{
    /// <summary>検査用の analyzer と抑止器の source</summary>
    private const string Analyzers = """
        using System.Collections.Concurrent;
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.CSharp.Syntax;
        using Microsoft.CodeAnalysis.Diagnostics;
        using Microsoft.CodeAnalysis.Operations;

        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class MagicAnalyzer : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Magic = new("SV0001", "magic", "magic number", "test", DiagnosticSeverity.Warning, true);
            private static readonly DiagnosticDescriptor Unused = new("SV0002", "unused", "unused private method", "test", DiagnosticSeverity.Warning, true,
                customTags: new[] { WellKnownDiagnosticTags.CompilationEnd });

            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Magic, Unused);

            public override void Initialize(AnalysisContext context)
            {
                context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
                context.EnableConcurrentExecution();
                context.RegisterSyntaxNodeAction(node =>
                {
                    if (node.Node is LiteralExpressionSyntax { Token.ValueText: "43" })
                    {
                        throw new System.InvalidOperationException("cannot inspect literal");
                    }
                    if (node.Node is LiteralExpressionSyntax { Token.ValueText: "42" })
                    {
                        node.ReportDiagnostic(Diagnostic.Create(Magic, node.Node.GetLocation()));
                    }
                }, SyntaxKind.NumericLiteralExpression);
                context.RegisterCompilationStartAction(start =>
                {
                    var invoked = new ConcurrentDictionary<IMethodSymbol, bool>(SymbolEqualityComparer.Default);
                    var methods = new ConcurrentBag<IMethodSymbol>();
                    start.RegisterOperationAction(operation => invoked.TryAdd(((IInvocationOperation)operation.Operation).TargetMethod.OriginalDefinition, true),
                        OperationKind.Invocation);
                    start.RegisterSymbolAction(symbol =>
                    {
                        if (symbol.Symbol is IMethodSymbol { DeclaredAccessibility: Accessibility.Private, MethodKind: MethodKind.Ordinary } method)
                        {
                            methods.Add(method);
                        }
                    }, SymbolKind.Method);
                    start.RegisterCompilationEndAction(end =>
                    {
                        foreach (var method in methods)
                        {
                            if (!invoked.ContainsKey(method))
                            {
                                end.ReportDiagnostic(Diagnostic.Create(Unused, method.Locations[0]));
                            }
                        }
                    });
                });
            }
        }

        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class QuietSuppressor : DiagnosticSuppressor
        {
            private static readonly SuppressionDescriptor Quiet = new("SVS001", "SV0001", "quiet methods may use magic numbers");

            public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions => ImmutableArray.Create(Quiet);

            public override void ReportSuppressions(SuppressionAnalysisContext context)
            {
                foreach (var diagnostic in context.ReportedDiagnostics)
                {
                    var node = diagnostic.Location.SourceTree?.GetRoot(context.CancellationToken).FindNode(diagnostic.Location.SourceSpan);
                    if (node?.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText == "Quiet")
                    {
                        context.ReportSuppression(Suppression.Create(Quiet, diagnostic));
                    }
                }
            }
        }
        """;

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
