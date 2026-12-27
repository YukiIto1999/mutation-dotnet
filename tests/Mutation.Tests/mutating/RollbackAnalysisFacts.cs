using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>compile error から無効化する変異を選ぶ解析の検査</summary>
public sealed class RollbackAnalysisFacts
{
    /// <summary>error を囲む最も内側の変異だけを選び、囲む変異が無ければ同じ member の変異を全て、member にも変異が無ければ何も選ばないこと</summary>
    /// <param name="at">error の位置のソース</param>
    /// <param name="expected">無効化する変異の連番</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("1", "1")]
    [Arguments("1 + 2", "1")]
    [Arguments("Pick(1 + 2)", "0")]
    [Arguments("int", "0,1,2")]
    [Arguments("value;", "")]
    public async Task An_error_names_the_innermost_mutant_or_every_mutant_of_its_member(
        string at,
        string expected
    )
    {
        const string source = """
            public static class Subject
            {
                private static readonly int Field = Pick(1 + 2) - 3;
                private static int Pick(int value) => value;
            }
            """;
        var parsed = CSharpSyntaxTree.ParseText(source);
        var root = await parsed.GetRootAsync();
        SyntaxNode[] mutated =
        [
            root.DescendantNodes().OfType<InvocationExpressionSyntax>().Single(),
            root.DescendantNodes()
                .OfType<BinaryExpressionSyntax>()
                .Single(binary => binary.IsKind(SyntaxKind.AddExpression)),
            root.DescendantNodes().OfType<LiteralExpressionSyntax>().Last(),
        ];
        var tree = parsed.WithRootAndOptions(
            root.ReplaceNodes(
                mutated,
                (original, rewritten) =>
                    rewritten.WithAdditionalAnnotations(
                        new SyntaxAnnotation(
                            SchemataRewriter.AnnotationKind,
                            Array
                                .IndexOf(mutated, original)
                                .ToString(System.Globalization.CultureInfo.InvariantCulture)
                        )
                    )
            ),
            parsed.Options
        );
        var error = Diagnostic.Create(
            new DiagnosticDescriptor(
                "CS0029",
                "conversion",
                "conversion",
                "Compiler",
                DiagnosticSeverity.Error,
                true
            ),
            Location.Create(
                tree,
                new Microsoft.CodeAnalysis.Text.TextSpan(
                    source.IndexOf(at, StringComparison.Ordinal),
                    at.Length
                )
            )
        );

        await Assert
            .That(string.Join(',', RollbackAnalysis.FindCulprits([error]).Order()))
            .IsEqualTo(expected);
    }

    /// <summary>ソースの無い診断は、どの変異にも帰さないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_error_without_a_source_names_nothing()
    {
        var error = Diagnostic.Create(
            new DiagnosticDescriptor(
                "CS5001",
                "entry",
                "entry",
                "Compiler",
                DiagnosticSeverity.Error,
                true
            ),
            Location.None
        );

        await Assert.That(RollbackAnalysis.FindCulprits([error])).IsEmpty();
    }
}
