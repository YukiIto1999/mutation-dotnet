using TUnit.Core;

namespace Mutation.Tests;

/// <summary>is 式の根の否定と pattern の and と or の入れ替えの生成条件の検査</summary>
public sealed class PatternOperatorFacts
{
    /// <summary>根の pattern を not で包む・not を外す・and と or を括弧で保つ置換</summary>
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

    /// <summary>宣言変数を持つ pattern と否定すると決して一致しない pattern に対する否定の抑止</summary>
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

    /// <summary>and と or の入れ替えで再解析しても同じ結合になるように括弧を補うこと</summary>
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

    /// <summary>決して一致しない and への入れ替えを抑止し同じ式の否定を生成すること</summary>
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
}
