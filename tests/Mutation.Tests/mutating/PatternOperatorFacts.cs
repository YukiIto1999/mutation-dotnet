using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>is 式の根の否定と pattern の and と or の入れ替えの生成条件の検査</summary>
public sealed class PatternOperatorFacts
{
    /// <summary>根の pattern を not で包み、not を外し、and と or を括弧で保つ置換</summary>
    [Test]
    public async Task Root_patterns_are_negated_with_exact_replacements()
    {
        var source = """
            class C
            {
                bool A(object o) => o is null;
                bool B(object o) => o is not null;
                bool D(int v) => v is > 3;
                bool E(int v) => v is 1 or 2;
                bool F(object o) => o is string;
                bool G(object o) => o is not string;
                bool H(int v) => v is> 0;
            }
            """;
        var negations = Snippet
            .Collect(source)
            .Where(c => c.OperatorName == "IsPatternNegationMutator")
            .ToArray();

        await Assert
            .That(negations.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo([
                "o is not null",
                "o is null",
                "v is not > 3",
                "v is not (1 or 2)",
                "o is not string",
                "o is string",
                "v is not > 0",
            ]);
        await Assert
            .That(
                CandidatePatch
                    .Source(negations[3])
                    .Contains("bool E(int v) => v is not (1 or 2);", StringComparison.Ordinal)
            )
            .IsTrue();
        await Assert
            .That(
                negations
                    .Where(c => !CandidatePatch.ReparsesIdentically(c))
                    .Select(c => c.ReplacementText)
                    .ToArray()
            )
            .IsEmpty();
    }

    /// <summary>宣言変数を持つ pattern と、否定すると決して一致しない pattern の否定の抑止</summary>
    [Test]
    public async Task Negation_is_dropped_for_declarations_and_impossible_results()
    {
        var source = """
            class C
            {
                int A(object o) { if (o is string s) { return s.Length; } return 0; }
                bool B(object o) => o is var x && x != null;
                bool D(int v) => v is >= 0 or < 0;
            }
            """;
        var candidates = Snippet.Collect(source);

        await Assert
            .That(candidates.Any(c => c.OperatorName == "IsPatternNegationMutator"))
            .IsFalse();
        await Assert.That(candidates.Any(c => c.OperatorName == "BinaryPatternMutator")).IsFalse();
    }

    /// <summary>and と or の入れ替えで、再解析しても同じ結合になる括弧の補い</summary>
    [Test]
    public async Task Binary_patterns_swap_and_keep_their_grouping()
    {
        var source = "class C { bool M(int v) => v is > 0 and < 9 and not 5; }";
        var swaps = Snippet
            .Collect(source)
            .Where(c => c.OperatorName == "BinaryPatternMutator")
            .ToArray();

        await Assert
            .That(swaps.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["> 0 and < 9 or not 5", "(> 0 or < 9)"]);
        await Assert
            .That(swaps.Select(CandidatePatch.Source).ToArray())
            .IsEquivalentTo([
                "class C { bool M(int v) => v is > 0 and < 9 or not 5; }",
                "class C { bool M(int v) => v is (> 0 or < 9) and not 5; }",
            ]);
        await Assert
            .That(
                swaps
                    .Where(c => !CandidatePatch.ReparsesIdentically(c))
                    .Select(c => c.ReplacementText)
                    .ToArray()
            )
            .IsEmpty();
    }

    /// <summary>or から and への入れ替えは適用できる式に限り生成し網羅性を崩す switch では非生成</summary>
    [Test]
    public async Task Or_to_and_is_generated_without_breaking_switch_coverage()
    {
        var source = """
            class C
            {
                bool M(int v) => v is >= 0 or < 10;
                int S(int v) => v switch { >= 0 or >= -10 => 1, < -10 => 2 };
            }
            """;
        var swap = Snippet.Collect(source).Single(c => c.OperatorName == "BinaryPatternMutator");
        await Assert.That(swap.ReplacementText).IsEqualTo(">= 0 and < 10");
        await Assert.That(CandidatePatch.ReparsesIdentically(swap)).IsTrue();
    }

    /// <summary>決して一致しない and への入れ替えの抑止と、同じ式の否定の生成</summary>
    [Test]
    public async Task Impossible_and_swap_is_dropped()
    {
        var candidates = Snippet.Collect("class C { bool M(char c) => c is 'a' or 'b'; }");

        await Assert.That(candidates.Any(c => c.OperatorName == "BinaryPatternMutator")).IsFalse();
        await Assert
            .That(
                candidates.Single(c => c.OperatorName == "IsPatternNegationMutator").ReplacementText
            )
            .IsEqualTo("c is not ('a' or 'b')");
    }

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
