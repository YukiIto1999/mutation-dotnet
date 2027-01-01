using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>減算のある型の method を見るたびにその型の宣言全体に Error を報告する analyzer</summary>
    private const string GlanceRule = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.Diagnostics;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Glance : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Rule = new("GLANCE1", "glance", "glance", "Use", DiagnosticSeverity.Error, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];
            public override void Initialize(AnalysisContext c) => c.RegisterSyntaxNodeAction(n =>
            {
                foreach (var part in n.ContainingSymbol.ContainingType.DeclaringSyntaxReferences)
                {
                    if (part.GetSyntax().ToString().Contains(" - "))
                        n.ReportDiagnostic(Diagnostic.Create(Rule, part.GetSyntax().GetLocation()));
                }
            }, SyntaxKind.MethodDeclaration);
        }
        """;

    /// <summary>参照を消した編集と参照先の型の中の編集をまとめて検査しても使われなくなった宣言の Error を参照を消した編集のものとすること</summary>
    /// <param name="declared">参照先の型</param>
    /// <param name="call">参照を消す文</param>
    [Test]
    [Arguments("static class Helper", "Helper.Only(n);")]
    [Arguments("class Helper<T>", "Helper<int>.Only(n);")]
    public async Task A_removed_reference_is_blamed_even_beside_an_edit_of_the_declaring_type(
        string declared,
        string call
    )
    {
        var result = await CollectWithAsync(
            UnusedMethodRule,
            [],
            $$"""
            public class Number { public void Apply(int n) { {{call}} } }
            public {{declared}}
            {
                internal static void Only(int n) { }
                public static void Log(System.Collections.Generic.List<int> xs) { xs.Add(1); }
            }
            """,
            ["StatementRemover"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo([call]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["xs.Add(1);"]);
    }

    /// <summary>参照を消して初めて出る昇格警告を抑止器が外すなら受け入れとし外さなければ拒否すること</summary>
    /// <param name="note">文書の中の comment (抑止器の判断を変えるもの)</param>
    /// <param name="rejected">拒否されるか</param>
    [Test]
    [Arguments("", false)]
    [Arguments("/* a - b */", true)]
    public async Task Promoted_whole_compilation_warnings_are_left_to_the_suppressor(
        string note,
        bool rejected
    )
    {
        var routes = await RoutesAsync(
            EditedSuppressor.Replace("CS1030", "CS0649"),
            ["/warnaserror+"],
            $"class C {{ {note} int total; public void Add(int n) {{ total += n; }} public int Total() => total * 2; }}",
            ("total += n;", "")
        );

        await Assert
            .That(routes)
            .IsEquivalentTo([rejected ? SourceRoute.Rejected : SourceRoute.Schemata]);
    }

    /// <summary>Error にならない未使用の警告が元からあっても別の未使用の警告を Error にする設定で参照を消す編集を拒否しないこと</summary>
    [Test]
    public async Task Unpromoted_whole_compilation_warnings_do_not_reject_edits()
    {
        var routes = await RoutesAsync(
            null,
            ["/warnaserror+:CS0414"],
            "class C { int unread; int seed = System.Environment.TickCount; public int Read() => seed; }",
            ("System.Environment.TickCount", "1")
        );

        await Assert.That(routes).IsEquivalentTo([SourceRoute.Schemata]);
    }

    /// <summary>入れ子の型の編集でも外側の型に出た Error を見落とさないこと</summary>
    [Test]
    public async Task Edits_in_a_nested_type_are_checked_in_the_enclosing_type()
    {
        var result = await CollectWithAsync(
            SignRule.Replace("if (type.Decl", "if (type.ContainingType is null && type.Decl"),
            [],
            "public class Number { public int Value => 1; public class Step { public int Next(int n) { return n + 1; } } }",
            ["BinaryOperatorMutator"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
        await Assert.That(result.Mutants).IsEmpty();
    }

    /// <summary>入れ子の型に出た Error では外側の型に触れない編集を検査し直さないこと</summary>
    [Test]
    public async Task An_error_in_a_nested_type_does_not_recheck_edits_of_other_types()
    {
        const string checks = "whole checks without the call in Registry";
        var result = await CollectWithAsync(
            UnusedMethodRule.Replace(
                "foreach (var m in e",
                $$"""
                if (!e.Compilation.SyntaxTrees.Any(t => t.ToString().Contains("xs.Add(1);")))
                    System.AppDomain.CurrentDomain.SetData("{{checks}}", System.AppDomain.CurrentDomain.GetData("{{checks}}") + "|");
                foreach (var m in e
                """
            ),
            [],
            """
            public class Number { public class Step { public void Apply(int n) { Count(n); } private void Count(int n) { } } }
            public class Registry { public void Log(System.Collections.Generic.List<int> xs) { xs.Add(1); } }
            """,
            ["StatementRemover"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["Count(n);"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["xs.Add(1);"]);
        await Assert.That(AppDomain.CurrentDomain.GetData(checks)).IsEqualTo("|");
    }

    /// <summary>参照を消す編集が原因でその編集が触れていない型に出た Error もその編集のものとすること</summary>
    [Test]
    public async Task An_error_reported_in_an_untouched_type_is_blamed_on_the_edit()
    {
        var result = await CollectWithAsync(
            UnusedMethodRule.Replace(
                "m.Locations[0]",
                "e.Compilation.GetTypeByMetadataName(\"Registry\").Locations[0]"
            ),
            [],
            "public class Number { public void Apply(int n) { Count(n); } private void Count(int n) { } }\n"
                + "public class Registry { }",
            ["StatementRemover"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["Count(n);"]);
        await Assert.That(result.Mutants).IsEmpty();
    }

    /// <summary>まとめて検査した編集の Error が別の編集の範囲の検査にも現れるときは Error を生む編集だけを拒否すること</summary>
    [Test]
    public async Task An_error_caused_by_another_edit_is_not_blamed_on_the_member_that_sees_it()
    {
        var result = await CollectWithAsync(
            GlanceRule,
            [],
            "public class Number { public int Twice(int n) { return n * 2; } public int After(int n) { return n + 1; } }",
            ["BinaryOperatorMutator"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["n * 2"]);
    }
}
