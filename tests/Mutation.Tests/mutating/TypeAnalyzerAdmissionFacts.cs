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

    /// <summary>宣言のどこかに減算がある型の、Value の位置に Error を報告する、型の symbol の動作の analyzer</summary>
    private const string SignRule = """
        using System.Collections.Immutable;
        using System.Linq;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.Diagnostics;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Sign : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Rule = new("SIGN1", "sign", "sign", "Use", DiagnosticSeverity.Error, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];
            public override void Initialize(AnalysisContext c) => c.RegisterSymbolAction(s =>
            {
                var type = (INamedTypeSymbol)s.Symbol;
                if (type.DeclaringSyntaxReferences.Any(r => r.GetSyntax().ToString().Contains(" - ")))
                    s.ReportDiagnostic(Diagnostic.Create(Rule, type.GetMembers("Value").Single().Locations[0]));
            }, SymbolKind.NamedType);
        }
        """;

    /// <summary>型の symbol の動作の analyzer が、編集した member の外の別の partial 宣言に報告する Error の振り分け</summary>
    [Test]
    public async Task Type_symbol_analyzers_see_errors_in_other_partial_declarations()
    {
        var result = await CollectWithAsync(
            UnassignedPropertyRule,
            [],
            [
                (
                    "Number.cs",
                    "public partial class Number\n{\n    public Number(int n)\n    {\n        Value = n;\n        System.Console.WriteLine(n);\n    }\n}"
                ),
                (
                    "Number.Value.cs",
                    "public partial class Number\n{\n    public int Value { get; }\n}"
                ),
            ],
            ["StatementRemover"]
        );
        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["Value = n;"]);
        await Assert
            .That(result.Mutants.Select(m => m.Original))
            .IsEquivalentTo(["System.Console.WriteLine(n);"]);
    }

    /// <summary>member に閉じない初期化子の編集でも、名前空間の中の別の partial 宣言に出た Error を見落とさないこと</summary>
    [Test]
    public async Task Field_edits_are_checked_across_partial_declarations_in_a_namespace()
    {
        var result = await CollectWithAsync(
            SignRule,
            [],
            [
                (
                    "Number.cs",
                    "namespace App; public partial class Number { private int seed = System.Environment.ProcessorCount + 1; }"
                ),
                (
                    "Number.Value.cs",
                    "namespace App; public partial class Number { public int Value => seed * 2; }"
                ),
            ],
            ["BinaryOperatorMutator"]
        );

        await Assert
            .That(result.SourceOnly.Select(m => m.Original))
            .IsEquivalentTo(["System.Environment.ProcessorCount + 1"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["seed * 2"]);
    }

    /// <summary>トップレベル文の編集でも、Program の別の partial 宣言に出た Error を見落とさないこと</summary>
    [Test]
    public async Task Top_level_edits_are_checked_across_the_partial_declarations_of_the_program()
    {
        var result = await CollectWithAsync(
            SignRule,
            ["/target:exe"],
            [
                ("Program.cs", "System.Console.WriteLine(args.Length + 1);"),
                (
                    "Program.Value.cs",
                    "public partial class Program { public static int Value => System.Environment.ProcessorCount * 2; }"
                ),
            ],
            ["BinaryOperatorMutator"]
        );

        await Assert
            .That(result.SourceOnly.Select(m => m.Original))
            .IsEquivalentTo(["args.Length + 1"]);
        await Assert
            .That(result.Mutants.Select(m => m.Original))
            .IsEquivalentTo(["System.Environment.ProcessorCount * 2"]);
    }

    /// <summary>csc が読めない analyzer 参照があれば、候補の受け入れを確定せず SDK に回すこと</summary>
    /// <param name="content">参照先の file の中身。file が無ければ不在</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(null)]
    [Arguments("not an assembly")]
    public async Task Unreadable_analyzer_references_require_the_build(string? content)
    {
        var file = Path.Combine(Path.GetTempPath(), $"mutation-analyzer-{Guid.NewGuid():N}.dll");
        try
        {
            if (content is not null)
                await File.WriteAllTextAsync(file, content);
            var result = await CollectWithAsync(
                null,
                [$"/analyzer:{file}"],
                [("Number.cs", "class Number { int Apply(int n) => n + 1; }")],
                ["BinaryOperatorMutator"]
            );

            await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
            await Assert.That(result.Mutants).IsEmpty();
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>analyzer と追加の引数を与えた複数文書の対象での候補の振り分け</summary>
    private static async Task<CollectedMutations> CollectWithAsync(
        string? plugin,
        string[] options,
        (string Name, string Text)[] sources,
        string[] operators
    )
    {
        var directory = Directory.CreateTempSubdirectory("mutation-analyzer-admission");
        try
        {
            var target = await LoadTargetAsync(directory.FullName, plugin, options, sources);
            var policy = new MutationPolicy(
                MutationScope.FromPatterns([]),
                null,
                new HashSet<string>(),
                new HashSet<string>()
            )
            {
                Operators = operators,
            };
            return await MutationNumbering.CollectAsync(target, policy);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>検査用の source と analyzer を csc の引数で読み込んだ対象</summary>
    private static async Task<LoadedTarget> LoadTargetAsync(
        string root,
        string? plugin,
        string[] options,
        (string Name, string Text)[] sources
    )
    {
        var args = new List<string> { "/target:library", "/out:Number.dll" };
        foreach (var (name, text) in sources)
        {
            var file = Path.Combine(root, name);
            await File.WriteAllTextAsync(file, text);
            args.Add(file);
        }

        args.AddRange(options);
        if (plugin is not null)
            args.Add($"/analyzer:{Emit(root, "Plugin", plugin, GeneratorReferences)}");
        args.AddRange(
            Snippet
                .References.OfType<PortableExecutableReference>()
                .Select(r => $"/reference:{r.FilePath}")
        );
        return TargetCompilationLoader.Load(
            new CscInvocation(
                Path.Combine(root, "Number.csproj"),
                args,
                Path.Combine(root, "Number.dll")
            )
        );
    }
}
