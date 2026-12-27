using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>null 合体の左右の落としと優先順位の逆転を、意味を変える候補に限る検査</summary>
public sealed class SemanticFilterCoalesceFacts
{
    /// <summary>null 許容値型の合体に対する左側落としの抑止</summary>
    [Test]
    public async Task Nullable_value_coalesce_keeps_only_the_right_drop()
    {
        var candidates = Snippet.Collect("class C { int M(int? a) => a ?? 5; }");
        var drops = candidates.Where(c => c.OperatorName == "NullCoalesceMutator").ToArray();
        await Assert.That(drops.Length).IsEqualTo(1);
        await Assert.That(drops[0].ReplacementText).IsEqualTo("5");
    }

    /// <summary>参照型の合体に対する両側落としの生成</summary>
    [Test]
    public async Task Reference_coalesce_yields_both_drops()
    {
        var candidates = Snippet.Collect("class C { string M(string? a, string b) => a ?? b; }");
        await Assert
            .That(candidates.Count(c => c.OperatorName == "NullCoalesceMutator"))
            .IsEqualTo(2);
    }

    /// <summary>両側に値がある入力ではじめて検出する優先順位の逆転</summary>
    [Test]
    public async Task Reversed_coalescing_preserves_the_fallback_and_changes_the_both_present_case()
    {
        const string source =
            "#nullable enable\npublic class C { public static string? Pick(string? a, string? b, string? c) => a ?? b ?? c; }";
        var candidate = Snippet
            .Collect(source)
            .Select((item, id) => (item, id))
            .Single(p =>
                p.item.OperatorName == nameof(NullCoalesceMutator)
                && p.item.ReplacementText == "(b ?? c) ?? a"
            );
        await Assert.That(CandidatePatch.ReparsesIdentically(candidate.item)).IsTrue();
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var pick = assembly
            .GetType("C")!
            .GetMethod("Pick")!
            .CreateDelegate<Func<string?, string?, string?, string?>>();
        await Assert.That(pick("left", "middle", "right")).IsEqualTo("left");
        assembly
            .GetType("MutationInjected.MutantSwitch")!
            .GetMethod("Activate")!
            .Invoke(null, [candidate.id, long.MaxValue]);
        await Assert.That(pick("left", null, null)).IsEqualTo("left");
        await Assert.That(pick(null, null, "right")).IsEqualTo("right");
        await Assert.That(pick("left", "middle", "right")).IsEqualTo("middle");
    }

    /// <summary>nullable 値型の選択で意味を変える候補への限定</summary>
    [Test]
    public async Task Nullable_coalescing_preserves_binding_and_skips_identity_reversal()
    {
        const string source =
            "#nullable enable\nclass C { int? M(int? a, int? b) => a ?? b; string? Id(string? x) => x ?? x; object? Wide(string? s, object? o) => s ?? o; }";
        var candidates = Snippet
            .Collect(source)
            .Where(c => c.OperatorName == nameof(NullCoalesceMutator))
            .ToArray();
        await Assert
            .That(
                candidates
                    .Where(c => c.Target.ToString() == "a ?? b")
                    .Select(c => c.ReplacementText)
                    .ToArray()
            )
            .IsEquivalentTo(["a", "b", "b ?? a"]);
        await Assert.That(candidates.Any(c => c.ReplacementText is "x ?? x" or "o ?? s")).IsFalse();
    }

    /// <summary>同じメンバーまたは呼び出しの順を入れ替えても検査にならないこと</summary>
    [Test]
    public async Task Identical_member_reads_and_calls_do_not_create_priority_mutants()
    {
        const string source = """
            #nullable enable
            class C {
                string? field; string? P => field; string? Read() => P;
                string? A() => P ?? P;
                string? B() => field ?? field;
                string? C1() => Read() ?? Read();
                string? D() => this.P ?? this.P;
                string? E() => Read() ?? P;
                string? ReadOther() => field;
                string? F() => Read() ?? ReadOther();
                string? Capture(int n, [System.Runtime.CompilerServices.CallerArgumentExpression("n")] string? text = null) => text;
                string? Spelling() => Capture(1 +2) ?? Capture(1+ 2);
            }
            """;
        var reversals = Snippet
            .Collect(source)
            .Where(c =>
                c.OperatorName == nameof(NullCoalesceMutator)
                && c.ReplacementText.Contains("??", StringComparison.Ordinal)
            )
            .Select(c => c.Target.ToString())
            .ToArray();
        await Assert
            .That(reversals)
            .IsEquivalentTo([
                "Read() ?? P",
                "Read() ?? ReadOther()",
                "Capture(1 +2) ?? Capture(1+ 2)",
            ]);
    }
}
