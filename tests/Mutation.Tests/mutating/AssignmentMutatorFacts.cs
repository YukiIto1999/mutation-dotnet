using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>代入演算子の置換候補の検査</summary>
public sealed class AssignmentMutatorFacts
{
    /// <summary>複合代入の同系統への残り二方向の置換候補の集合</summary>
    /// <param name="original">変異元の複合代入演算子</param>
    /// <param name="first">一つ目の代入候補</param>
    /// <param name="second">二つ目の代入候補</param>
    [Test]
    [Arguments("&=", "|=", "^=")]
    [Arguments("|=", "&=", "^=")]
    [Arguments("^=", "&=", "|=")]
    [Arguments("<<=", ">>=", ">>>=")]
    [Arguments(">>=", "<<=", ">>>=")]
    [Arguments(">>>=", "<<=", ">>=")]
    public async Task Compound_assignments_generate_both_other_directions(
        string original,
        string first,
        string second
    )
    {
        var candidates = Snippet
            .Collect($"class C {{ void Update(int[] a, int b) {{ a[0] {original} b; }} }}")
            .Where(candidate => candidate.OperatorName == nameof(AssignmentMutator))
            .ToArray();

        await Assert.That(candidates.Length).IsEqualTo(2);
        await Assert
            .That(candidates.Select(candidate => candidate.ReplacementText).ToArray())
            .IsEquivalentTo([$"a[0] {first} b", $"a[0] {second} b"]);
        await Assert.That(candidates.All(CandidatePatch.ReparsesIdentically)).IsTrue();
    }

    /// <summary>組み込みの符号なし入力に対する等価な右シフト代入の排除</summary>
    [Test]
    public async Task Unsigned_assignment_does_not_duplicate_right_shift_behavior()
    {
        const string source =
            "class C { uint Shift(uint value, int amount) => value >>>= amount; }";
        var candidate = Snippet
            .Collect(source)
            .Single(c => c.OperatorName == nameof(AssignmentMutator));

        await Assert.That(candidate.ReplacementText).IsEqualTo("value <<= amount");
    }

    /// <summary>対応する演算子が未定義の複合代入候補の排除</summary>
    [Test]
    public async Task User_defined_assignment_requires_a_bindable_replacement()
    {
        const string source =
            "class C { public static C operator &(C a, C b) => a; C Update(C a, C b) => a &= b; }";

        await Assert
            .That(
                Snippet
                    .Collect(source)
                    .Any(candidate => candidate.OperatorName == nameof(AssignmentMutator))
            )
            .IsFalse();
    }

    /// <summary>イベントの初期化と動的に束縛される代入は変えず、通常の delegate の初期化だけを置換すること</summary>
    [Test]
    public async Task Dynamic_updates_and_event_initialization_are_not_assignment_swaps()
    {
        const string source = """
            using System;
            class C
            {
                event Action Changed;
                Action callback;
                void Update(Action handler, dynamic counter)
                {
                    Changed ??= handler;
                    callback ??= handler;
                    counter += 1;
                }
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var assignments = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<AssignmentExpressionSyntax>();
        var op = new AssignmentMutator();
        var candidate = assignments
            .SelectMany(assignment => op.Candidates(assignment, model))
            .Single();
        await Assert.That(candidate.ReplacementText).IsEqualTo("callback = handler");
    }
}
