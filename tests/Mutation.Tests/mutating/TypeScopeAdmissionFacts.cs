using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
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

    /// <summary>同じ型の別の member の編集が招いた Error を、その型を編集した他の変異のものとしないこと</summary>
    [Test]
    public async Task Edits_in_one_type_are_not_blamed_for_each_others_errors()
    {
        var result = await CollectWithAsync(
            SignRule,
            [],
            [
                (
                    "Number.cs",
                    "public class Number { public int Value => 1; int Next(int n) { return n + 1; } int Twice(int n) { return n * 2; } }"
                ),
            ],
            ["BinaryOperatorMutator"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["n * 2"]);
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
}
