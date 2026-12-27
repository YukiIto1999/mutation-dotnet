using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>呼ばれず nameof でも指されない、公開でない method を compilation の終わりに Error で報告する analyzer</summary>
    private const string UnusedMethodRule = """
        using System.Collections.Concurrent;
        using System.Collections.Immutable;
        using System.Linq;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.Diagnostics;
        using Microsoft.CodeAnalysis.Operations;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Unused : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Rule = new("UNUSED1", "unused", "unused", "Use", DiagnosticSeverity.Error, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];
            public override void Initialize(AnalysisContext c) => c.RegisterCompilationStartAction(s =>
            {
                var used = new ConcurrentDictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
                s.RegisterOperationAction(o => used[((IInvocationOperation)o.Operation).TargetMethod.OriginalDefinition] = true, OperationKind.Invocation);
                s.RegisterSyntaxNodeAction(n =>
                {
                    foreach (var named in n.SemanticModel.GetSymbolInfo(n.Node).CandidateSymbols) used[named.OriginalDefinition] = true;
                }, SyntaxKind.IdentifierName);
                s.RegisterCompilationEndAction(e =>
                {
                    foreach (var m in e.Compilation.GetSymbolsWithName(_ => true, SymbolFilter.Member).OfType<IMethodSymbol>())
                        if (m.DeclaredAccessibility is Accessibility.Private or Accessibility.Internal && m.MethodKind == MethodKind.Ordinary && !used.ContainsKey(m))
                            e.ReportDiagnostic(Diagnostic.Create(Rule, m.Locations[0]));
                });
            });
        }
        """;

    /// <summary>減算を見ると例外を投げる Info だけの analyzer</summary>
    private const string CrashingRule = """
        using System;
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.Diagnostics;
        using Microsoft.CodeAnalysis.Operations;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Crash : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Rule = new("CRASH1", "crash", "crash", "Use", DiagnosticSeverity.Info, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];
            public override void Initialize(AnalysisContext c) => c.RegisterOperationAction(o =>
            {
                if (((IBinaryOperation)o.Operation).OperatorKind == BinaryOperatorKind.Subtract) throw new InvalidOperationException("subtraction");
            }, OperationKind.Binary);
        }
        """;

    /// <summary>減算を含む文書の先頭に Error を報告し、型の誤りがあると失敗する semantic model の analyzer</summary>
    private const string DocumentRule = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.Diagnostics;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Head : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Rule = new("HEAD1", "head", "head", "Use", DiagnosticSeverity.Error, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];
            public override void Initialize(AnalysisContext c) => c.RegisterSemanticModelAction(m =>
            {
                if (System.Linq.Enumerable.Any(m.SemanticModel.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error))
                    throw new System.InvalidOperationException("invalid model");
                if (m.SemanticModel.SyntaxTree.ToString().Contains(" - "))
                    m.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(m.SemanticModel.SyntaxTree, new Microsoft.CodeAnalysis.Text.TextSpan(0, 1))));
            });
        }
        """;

    /// <summary>減算の位置に Error を、除算の位置に警告を報告する member 範囲の analyzer</summary>
    private const string SubtractionRule = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.Diagnostics;
        using Microsoft.CodeAnalysis.Operations;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Minus : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Rule = new("MINUS1", "minus", "minus", "Use", DiagnosticSeverity.Error, true);
            private static readonly DiagnosticDescriptor Note = new("DIV1", "divide", "divide", "Use", DiagnosticSeverity.Warning, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule, Note];
            public override void Initialize(AnalysisContext c) => c.RegisterOperationAction(o =>
            {
                if (((IBinaryOperation)o.Operation).OperatorKind == BinaryOperatorKind.Subtract) o.ReportDiagnostic(Diagnostic.Create(Rule, o.Operation.Syntax.GetLocation()));
                if (((IBinaryOperation)o.Operation).OperatorKind == BinaryOperatorKind.Divide) o.ReportDiagnostic(Diagnostic.Create(Note, o.Operation.Syntax.GetLocation()));
            }, OperationKind.Binary);
        }
        """;

    /// <summary>参照を消す編集だけが compilation の終わりの analyzer の Error を生む場合の振り分け</summary>
    [Test]
    public async Task Removing_the_only_call_is_checked_by_compilation_end_analyzers()
    {
        var result = await CollectWithAsync(
            UnusedMethodRule,
            [],
            "public class Number { public int Apply(int n) { Count(n); return n * 2; } private void Count(int n) { } }",
            ["StatementRemover", "BinaryOperatorMutator"]
        );
        await Assert.That(result.SourceOnly.Select(m => m.Original)).Contains("Count(n);");
        await Assert.That(result.Mutants.Select(m => m.Original)).Contains("n * 2");
    }

    /// <summary>参照を消す編集をまとめて全体検査しても、compilation の終わりの Error を生む編集だけを SDK へ回すこと</summary>
    [Test]
    public async Task Reference_removals_checked_together_are_routed_by_the_types_they_touch()
    {
        var result = await CollectWithAsync(
            UnusedMethodRule,
            [],
            "public class Number { public int Apply(int n) { Count(n); return n; } private void Count(int n) { } }\n"
                + "public class Other { public void Log(System.Collections.Generic.List<int> xs) { xs.Add(1); } }",
            ["StatementRemover"]
        );
        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["Count(n);"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["xs.Add(1);"]);
    }

    /// <summary>警告を Error にする設定でだけ analyzer の例外が編集を SDK へ回すこと</summary>
    [Test]
    [Arguments("/warnaserror+", true)]
    [Arguments("/warnaserror-", false)]
    public async Task Analyzer_exceptions_route_the_edit_only_when_warnings_fail_the_build(
        string option,
        bool routed
    )
    {
        var result = await CollectWithAsync(
            CrashingRule,
            [option],
            "public class Number { public int Apply(int n) => n + 1; }",
            ["BinaryOperatorMutator"]
        );
        await Assert
            .That(result.SourceOnly.Select(m => m.Original).Contains("n + 1"))
            .IsEqualTo(routed);
        await Assert
            .That(result.Mutants.Select(m => m.Original).Contains("n + 1"))
            .IsEqualTo(!routed);
    }

    /// <summary>編集した member の外に報告する文書単位の analyzer の Error の振り分け</summary>
    [Test]
    public async Task Document_analyzers_see_errors_outside_the_edited_member()
    {
        var result = await CollectWithAsync(
            DocumentRule,
            [],
            "public class Number\n{\n    public int Apply(int n) => n + 1;\n    public int Twice(int n) => n * 2;\n}",
            ["BinaryOperatorMutator"]
        );
        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["n * 2"]);
    }

    /// <summary>警告を Error にする設定で、文を消して field が未代入になる編集の振り分け</summary>
    [Test]
    public async Task Removing_the_only_assignment_fails_on_the_unassigned_field_warning()
    {
        var result = await CollectWithAsync(
            null,
            ["/warnaserror+"],
            "public class Number { private int total; public void Add(int n) { total += n; } public int Total() => total * 2; }",
            ["StatementRemover", "BinaryOperatorMutator"]
        );
        await Assert.That(result.SourceOnly.Select(m => m.Original)).Contains("total += n;");
        await Assert.That(result.Mutants.Select(m => m.Original)).Contains("total * 2");
    }

    /// <summary>同じ文書の別々の member の編集を一つの compilation で検査しても、Error を生む編集だけを SDK へ回すこと</summary>
    [Test]
    public async Task Edits_checked_together_are_routed_by_their_own_member()
    {
        var result = await CollectWithAsync(
            SubtractionRule,
            [],
            "public class Number\n{\n    public void Log(System.Collections.Generic.List<int> xs) { xs.Add(1); }\n"
                + "    public int Apply(int n) => n + 1;\n    public int Twice(int n) { int t = n * 2; return t; }\n}",
            ["StatementRemover", "BinaryOperatorMutator"]
        );
        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).Contains("xs.Add(1);");
        await Assert.That(result.Mutants.Select(m => m.Original)).Contains("n * 2");
    }

    /// <summary>警告を Error にする設定で、抑止器の判断が編集で変わる nullable の警告の振り分け</summary>
    [Test]
    public async Task Suppressed_nullable_errors_are_reevaluated_on_each_edit()
    {
        var result = await CollectWithAsync(
            EditedSuppressor.Replace("CS1030", "CS8602"),
            ["/warnaserror+"],
            "#nullable enable\npublic class Number\n{\n    private static string? text;\n    public static void Set(string? value) => text = value;\n"
                + "    public int Apply(int n) => text.Length + n;\n    public int Twice(int n) => n * 2;\n}",
            ["BinaryOperatorMutator"]
        );
        await Assert
            .That(result.SourceOnly.Select(m => m.Original))
            .IsEquivalentTo(["text.Length + n"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["n * 2"]);
    }

    /// <summary>analyzer と追加の引数を与えた一文書の対象での候補の振り分け</summary>
    private static Task<CollectedMutations> CollectWithAsync(
        string? plugin,
        string[] options,
        string source,
        string[] operators
    ) => CollectWithAsync(plugin, options, [("Number.cs", source)], operators);
}
