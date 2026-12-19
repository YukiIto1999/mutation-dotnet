using Microsoft.CodeAnalysis;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>型のどの宣言でも代入されない get だけの property に Error を報告する、型の symbol の動作の analyzer</summary>
    private const string UnassignedPropertyRule = """
        using System.Collections.Immutable;
        using System.Linq;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp.Syntax;
        using Microsoft.CodeAnalysis.Diagnostics;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Unassigned : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Rule = new("UNASSIGNED1", "unassigned", "unassigned", "Use", DiagnosticSeverity.Error, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];
            public override void Initialize(AnalysisContext c) => c.RegisterSymbolAction(s =>
            {
                var type = (INamedTypeSymbol)s.Symbol;
                var assigned = type.DeclaringSyntaxReferences
                    .SelectMany(r => r.GetSyntax().DescendantNodes().OfType<AssignmentExpressionSyntax>())
                    .Select(a => a.Left.ToString())
                    .ToHashSet();
                foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
                    if (property.SetMethod is null && !assigned.Contains(property.Name))
                        s.ReportDiagnostic(Diagnostic.Create(Rule, property.Locations[0]));
            }, SymbolKind.NamedType);
        }
        """;

    /// <summary>型の symbol の動作の analyzer が、編集した member の外の別の partial 宣言に報告する Error の振り分け</summary>
    [Test]
    public async Task Type_symbol_analyzers_see_errors_in_other_partial_declarations()
    {
        var result = await CollectWithAsync(UnassignedPropertyRule, [],
            [
                ("Number.cs", "public partial class Number\n{\n    public Number(int n)\n    {\n        Value = n;\n        System.Console.WriteLine(n);\n    }\n}"),
                ("Number.Value.cs", "public partial class Number\n{\n    public int Value { get; }\n}"),
            ],
            ["StatementRemover"]);
        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["Value = n;"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["System.Console.WriteLine(n);"]);
    }

    /// <summary>analyzer と追加の引数を与えた複数文書の対象での候補の振り分け</summary>
    private static async Task<CollectedMutations> CollectWithAsync(string? plugin, string[] options, (string Name, string Text)[] sources, string[] operators)
    {
        var directory = Directory.CreateTempSubdirectory("mutation-analyzer-admission");
        try
        {
            var root = directory.FullName;
            var args = new List<string> { "/target:library", "/out:Number.dll" };
            foreach (var (name, text) in sources)
            {
                var file = Path.Combine(root, name);
                await File.WriteAllTextAsync(file, text);
                args.Add(file);
            }

            args.AddRange(options);
            if (plugin is not null) args.Add($"/analyzer:{Emit(root, "Plugin", plugin, GeneratorReferences)}");
            args.AddRange(Snippet.References.OfType<PortableExecutableReference>().Select(r => $"/reference:{r.FilePath}"));
            var target = TargetCompilationLoader.Load(new CscInvocation(Path.Combine(root, "Number.csproj"), args, Path.Combine(root, "Number.dll")));
            var policy = new MutationPolicy(MutationScope.FromPatterns([]), null, new HashSet<string>(), new HashSet<string>()) { Operators = operators };
            return await MutationNumbering.CollectAsync(target, policy);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
