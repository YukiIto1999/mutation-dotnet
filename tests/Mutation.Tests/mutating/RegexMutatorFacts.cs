using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>Regex の pattern の置換と文字列引数の境界の検査</summary>
public sealed class RegexMutatorFacts
{
    /// <summary>anchor と量指定子と文字種の略記の正確な書き換え</summary>
    [Test]
    public async Task Anchors_shorthands_and_quantifiers_have_exact_replacements()
    {
        var candidates = Patterns(@"^a\d+$");

        await Assert
            .That(candidates)
            .IsEquivalentTo([
                @"a\d+$",
                @"^a\D+$",
                "^ad+$",
                @"^a[\d\D]+$",
                @"^a\d$",
                @"^a\d+?$",
                @"^a\d{0,}$",
                @"^a\d{2,}$",
                @"^a\d+",
            ]);
    }

    /// <summary>文字クラスの反転と要素の除去と範囲の端の書き換え</summary>
    [Test]
    public async Task Class_edits_do_not_treat_literals_as_special_tokens()
    {
        await Assert
            .That(Patterns("[a-c]x"))
            .IsEquivalentTo(["[^a-c]x", @"[\w\W]x", "[b-c]x", "[a-b]x", "[a-d]x"]);
        await Assert.That(Patterns("[ab]")).IsEquivalentTo(["[^ab]", @"[\w\W]", "[b]", "[a]"]);
        await Assert.That(Patterns("[a^]")).IsEquivalentTo(["[^a^]", @"[\w\W]", "[a]"]);
        await Assert.That(Patterns("[^^a]")).IsEquivalentTo([@"[\^a]", @"[\w\W]", "[^a]", "[^^]"]);
        await Assert.That(Patterns(@"[\b]")).IsEquivalentTo([@"[^\b]", @"[\w\W]"]);
        await Assert.That(Patterns(@"\bxyz")).IsEquivalentTo(["xyz"]);
        await Assert.That(Patterns(@"\$\.\(")).IsEmpty();
    }

    /// <summary>
    /// 捕捉と先読みと回数の書き換え
    /// 遅延指定は回数を替えても残ること
    /// </summary>
    [Test]
    public async Task Groups_lookarounds_and_bounded_quantifiers_keep_their_boundaries()
    {
        await Assert
            .That(Patterns("(a)(?=b)c{2,3}?"))
            .IsEquivalentTo([
                "(?:a)(?=b)c{2,3}?",
                "(a)(?!b)c{2,3}?",
                "(a)(?=b)c",
                "(a)(?=b)c{1,3}?",
                "(a)(?=b)c{3,3}?",
                "(a)(?=b)c{2,2}?",
                "(a)(?=b)c{2,4}?",
            ]);
        await Assert.That(Patterns(@"\p{Lu}")).IsEquivalentTo([@"\P{Lu}"]);
    }

    /// <summary>解釈できない pattern と不正な置換の抑止</summary>
    [Test]
    [Arguments("(?x)^ a # ignored +")]
    [Arguments("^(?# ignored +)a$")]
    [Arguments("^[a-z-[aeiou]]$")]
    [Arguments(@"(a)\1")]
    [Arguments("*a")]
    public async Task Unsupported_and_invalid_patterns_yield_no_candidates(string pattern)
    {
        await Assert.That(Patterns(pattern)).IsEmpty();
    }

    /// <summary>本来の Regex の pattern 引数だけを書き換えること</summary>
    [Test]
    public async Task Only_a_resolved_regex_pattern_parameter_is_mutated()
    {
        var source = """"
            using System.Text.RegularExpressions;
            using Rx = System.Text.RegularExpressions.Regex;
            class C
            {
                Regex A() => new(pattern: "^a", options: RegexOptions.Multiline);
                Regex B() => new Rx(options: RegexOptions.None, pattern: "^b");
                bool D(string s) => Regex.IsMatch(input: s, pattern: """^d""");
                string E() => Rx.Replace(replacement: "^notPattern", pattern: @"^e", input: "^input");
                bool F(string s) => s.StartsWith("^f");
                Regex G(RegexOptions options) => new Regex("^g", options);
                Regex H() => new Regex("^h", RegexOptions.IgnorePatternWhitespace);
                Fake.Regex I() => new Fake.Regex("^i");
                Regex J(string s) => new Regex($"^{s}j");
            }
            namespace Fake { class Regex { public Regex(string pattern) { } } }
            """";
        var candidates = Snippet
            .Collect(source)
            .Where(c => c.OperatorName == "RegexMutator")
            .ToArray();

        await Assert
            .That(candidates.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["\"a\"", "\"b\"", "\"d\"", "\"e\""]);
        await Assert.That(candidates.All(CandidatePatch.ReparsesIdentically)).IsTrue();
    }

    /// <summary>普通の source と schemata の同じ置換による一致の変化</summary>
    [Test]
    public async Task Removing_the_start_anchor_changes_the_match()
    {
        var source = """
            using System.Text.RegularExpressions;
            public static class C { public static bool M(string s) => Regex.IsMatch(s, "^a+$"); }
            """;
        var (candidate, id) = Snippet
            .Collect(source)
            .Select((mutation, index) => (mutation, index))
            .Single(pair =>
                pair.mutation.OperatorName == "RegexMutator"
                && pair.mutation.ReplacementText == "\"a+$\""
            );
        await Assert
            .That(
                CandidatePatch
                    .Source(candidate)
                    .Contains("Regex.IsMatch(s, \"a+$\")", StringComparison.Ordinal)
            )
            .IsTrue();

        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var control = assembly.GetType("MutationInjected.MutantSwitch")!;
        var method = assembly.GetType("C")!.GetMethod("M")!;
        await Assert.That((bool)method.Invoke(null, ["ba"])!).IsFalse();
        control.GetMethod("Activate")!.Invoke(null, [id, long.MaxValue]);
        await Assert.That((bool)method.Invoke(null, ["ba"])!).IsTrue();
        control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);
    }

    private static string[] Patterns(string pattern)
    {
        var source =
            $"using System.Text.RegularExpressions; class C {{ Regex M() => new Regex({SymbolDisplay.FormatLiteral(pattern, true)}); }}";
        return Snippet
            .Collect(source)
            .Where(c => c.OperatorName == "RegexMutator")
            .Cast<MutationCandidate.ExpressionSwap>()
            .Select(swap => ((LiteralExpressionSyntax)swap.Apply(swap.Expression)).Token.ValueText)
            .ToArray();
    }
}
