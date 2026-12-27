using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>型のどこかに減算があると、その減算を最初の位置、見た method を追加の位置として、method ごとに Error を報告する analyzer</summary>
    private const string GlanceRule = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.Diagnostics;
        using Microsoft.CodeAnalysis.Text;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class Glance : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Rule = new("GLANCE1", "glance", "glance", "Use", DiagnosticSeverity.Error, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];
            public override void Initialize(AnalysisContext c) => c.RegisterSyntaxNodeAction(n =>
            {
                foreach (var part in n.ContainingSymbol.ContainingType.DeclaringSyntaxReferences)
                {
                    var at = part.GetSyntax().ToString().IndexOf(" - ");
                    if (at >= 0)
                        n.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(part.SyntaxTree, new TextSpan(part.Span.Start + at, 3)), [n.Node.GetLocation()]));
                }
            }, SyntaxKind.MethodDeclaration);
        }
        """;

    /// <summary>参照を消した編集と、参照先の型の中の編集をまとめて検査しても、使われなくなった宣言の Error を参照を消した編集のものとすること</summary>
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

    /// <summary>参照を消して初めて出る昇格警告を抑止器が外すなら受け入れ、外さなければ拒否すること</summary>
    /// <param name="note">抑止器の判断を変える、文書の中の comment</param>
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

    /// <summary>Error にならない未使用の警告が元からあっても、別の未使用の警告を Error にする設定で、参照を消す編集を拒否しないこと</summary>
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

    /// <summary>入れ子の型の編集でも、外側の型に出た Error を見落とさないこと</summary>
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

    /// <summary>まとめて検査した編集の Error が別の編集の範囲の検査にも現れるとき、Error の位置にある編集だけを拒否すること</summary>
    /// <param name="apart">二つの編集を別の文書の同じ位置に置くか</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task An_error_caused_by_another_edit_is_not_blamed_on_the_member_that_sees_it(
        bool apart
    )
    {
        const string head = "public partial class Number { ";
        const string twice = "public int Twice(int n) { return n * 2; } ";
        const string after = "public int After(int n) { return n + 1; } ";
        var result = await CollectWithAsync(
            GlanceRule,
            [],
            apart
                ? [("Twice.cs", $"{head}{twice}}}"), ("After.cs", $"{head}{after}}}")]
                : [("Number.cs", $"{head}{twice}{after}}}")],
            ["BinaryOperatorMutator"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["n * 2"]);
    }
}
