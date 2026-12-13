using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>compile error から無効化する注入箇所を選ぶ解析の検査</summary>
public sealed class RollbackAnalysisFacts
{
    /// <summary>無効化済みの static 計装を飛ばし、その内側の変異へ帰属させること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_disabled_static_key_passes_the_error_to_the_mutant_inside_it()
    {
        var parsed = CSharpSyntaxTree.ParseText("""
            public static class Subject
            {
                private static readonly int Field = Pick(1 + 2);
                private static int Pick(int value) => value;
            }
            """);
        var root = await parsed.GetRootAsync();
        var call = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var binary = call.DescendantNodes().OfType<BinaryExpressionSyntax>().Single();
        var annotated = root.ReplaceNodes(
            new SyntaxNode[] { call, binary },
            (original, rewritten) => original == call
                ? rewritten.WithAdditionalAnnotations(new SyntaxAnnotation(StaticContextRewriter.AnnotationKind, "0"))
                : rewritten.WithAdditionalAnnotations(new SyntaxAnnotation(SchemataRewriter.AnnotationKind, "7"))
        );
        var tree = parsed.WithRootAndOptions(annotated, parsed.Options);
        var target = (await tree.GetRootAsync()).DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var error = Diagnostic.Create(
            new DiagnosticDescriptor("CS0411", "inference", "inference", "Compiler", DiagnosticSeverity.Error, true),
            Location.Create(tree, target.Span)
        );

        var first = RollbackAnalysis.FindCulprits([error], new HashSet<string>());
        var second = RollbackAnalysis.FindCulprits([error], new HashSet<string>(first.StaticKeys));

        await Assert.That(first.StaticKeys.ToArray()).IsEquivalentTo(["0"]);
        await Assert.That(first.MutantIds.Count).IsEqualTo(0);
        await Assert.That(second.StaticKeys.Count).IsEqualTo(0);
        await Assert.That(second.MutantIds.ToArray()).IsEquivalentTo([7]);
    }
}
