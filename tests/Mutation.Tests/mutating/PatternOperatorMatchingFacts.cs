using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>is 式の根の否定と pattern の and と or の入れ替えを compile した mutant の一致の変化の検査</summary>
public sealed class PatternOperatorMatchingFacts
{
    /// <summary>switch 式と switch 文の pattern の入れ替えの compile と一致の変化</summary>
    [Test]
    public async Task Switch_binary_patterns_compile_and_change_matching()
    {
        var source = """
            public record P(int X, int Y);
            public static class C
            {
                public static int E(P p) => p switch { { X: > 0 } and { Y: > 0 } => 1, _ => 0 };

                public static int S(P p)
                {
                    switch (p)
                    {
                        case { X: > 0 } and { Y: > 0 }:
                            return 1;
                        default:
                            return 0;
                    }
                }
            }
            """;
        var indexed = Snippet
            .Collect(source)
            .Select((candidate, id) => (candidate, id))
            .Where(pair => pair.candidate.OperatorName == "BinaryPatternMutator")
            .ToArray();
        await Assert.That(indexed.Length).IsEqualTo(2);
        await Assert
            .That(
                CandidatePatch
                    .Source(indexed[0].candidate)
                    .Contains(
                        "p switch { { X: > 0 } or { Y: > 0 } => 1, _ => 0 }",
                        StringComparison.Ordinal
                    )
            )
            .IsTrue();
        await Assert
            .That(
                CandidatePatch
                    .Source(indexed[1].candidate)
                    .Contains("case { X: > 0 } or { Y: > 0 }:", StringComparison.Ordinal)
            )
            .IsTrue();

        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var control = assembly.GetType("MutationInjected.MutantSwitch")!;
        var holder = assembly.GetType("C")!;
        var point = Activator.CreateInstance(assembly.GetType("P")!, 1, -1);
        foreach (var (method, id) in new[] { ("E", indexed[0].id), ("S", indexed[1].id) })
        {
            await Assert.That((int)holder.GetMethod(method)!.Invoke(null, [point])!).IsEqualTo(0);
            control.GetMethod("Activate")!.Invoke(null, [id, long.MaxValue]);
            await Assert.That((int)holder.GetMethod(method)!.Invoke(null, [point])!).IsEqualTo(1);
            control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);
        }
    }

    /// <summary>根の否定の compile と一致の反転</summary>
    [Test]
    public async Task Root_negation_compiles_and_inverts_matching()
    {
        var source = "public static class C { public static bool M(object o) => o is null; }";
        var id = Snippet
            .Collect(source)
            .Select((candidate, index) => (candidate, index))
            .Single(pair => pair.candidate.OperatorName == "IsPatternNegationMutator")
            .index;
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var control = assembly.GetType("MutationInjected.MutantSwitch")!;
        var method = assembly.GetType("C")!.GetMethod("M")!;

        control.GetMethod("Activate")!.Invoke(null, [id, long.MaxValue]);
        await Assert.That((bool)method.Invoke(null, [null])!).IsFalse();
        control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);
        await Assert.That((bool)method.Invoke(null, [null])!).IsTrue();
    }

    /// <summary>修飾した列挙定数との一致を調べる式の反転</summary>
    [Test]
    public async Task Qualified_enum_member_negation_reverses_both_outcomes()
    {
        const string source = """
            public enum Standing { Rostered, Unknown }
            public static class Orders
            {
                public static bool Refused(int standing) => (Standing)standing is Standing.Unknown;
            }
            """;
        var (candidate, id) = Snippet
            .Collect(source)
            .Select((candidate, id) => (candidate, id))
            .Single(pair => pair.candidate.OperatorName == "IsPatternNegationMutator");
        await Assert.That(CandidatePatch.ReparsesIdentically(candidate)).IsTrue();
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var refused = assembly
            .GetType("Orders")!
            .GetMethod("Refused")!
            .CreateDelegate<Func<int, bool>>();
        var activate = assembly
            .GetType("MutationInjected.MutantSwitch")!
            .GetMethod("Activate")!
            .CreateDelegate<Action<int, long>>();
        await Assert.That((refused(0), refused(1))).IsEqualTo((false, true));
        activate(id, long.MaxValue);
        await Assert.That((refused(0), refused(1))).IsEqualTo((true, false));
    }

    /// <summary>入れ子の型との一致を調べる式の否定が、単体の source として同じ形に戻り、両方の結果を反転すること</summary>
    [Test]
    public async Task Nested_type_negation_reparses_identically_and_reverses_both_outcomes()
    {
        const string source = """
            public abstract class Shape
            {
                public sealed class Circle : Shape { }
                public sealed class Square : Shape { }
            }
            public static class Shapes
            {
                public static bool Round(Shape shape) => shape is Shape.Circle;
            }
            """;
        var (candidate, id) = Snippet
            .Collect(source)
            .Select((candidate, id) => (candidate, id))
            .Single(pair => pair.candidate.OperatorName == "IsPatternNegationMutator");
        await Assert.That(candidate.ReplacementText).IsEqualTo("shape is not Shape.Circle");
        await Assert.That(CandidatePatch.ReparsesIdentically(candidate)).IsTrue();
        var (tree, model) = Snippet.Parse(source);
        var test = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single()
            .ExpressionBody!.Expression;
        var patch = (
            (SourceRendering.Rendered)
                SourceEdits.Render(new IsPatternNegationMutator().Candidates(test, model).Single())
        ).Patch;
        await Assert
            .That(source[..patch.Start] + patch.Text + source[(patch.Start + patch.Length)..])
            .IsEqualTo(
                source.Replace(
                    "shape is Shape.Circle",
                    "shape is not Shape.Circle",
                    StringComparison.Ordinal
                )
            );
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var round = assembly.GetType("Shapes")!.GetMethod("Round")!;
        var circle = Activator.CreateInstance(assembly.GetType("Shape+Circle")!);
        var square = Activator.CreateInstance(assembly.GetType("Shape+Square")!);
        var activate = assembly
            .GetType("MutationInjected.MutantSwitch")!
            .GetMethod("Activate")!
            .CreateDelegate<Action<int, long>>();
        await Assert
            .That(((bool)round.Invoke(null, [circle])!, (bool)round.Invoke(null, [square])!))
            .IsEqualTo((true, false));
        activate(id, long.MaxValue);
        await Assert
            .That(((bool)round.Invoke(null, [circle])!, (bool)round.Invoke(null, [square])!))
            .IsEqualTo((false, true));
        activate(-1, long.MaxValue);
    }
}
