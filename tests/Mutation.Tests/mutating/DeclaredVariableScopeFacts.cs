using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>変数を宣言する式の変異を、変数の見える範囲に応じて切替 DLL か単体のソースのどちらかで必ず実行に回すことの検査</summary>
public sealed class DeclaredVariableScopeFacts
{
    /// <summary>宣言が lambda か switch 式の腕の中に閉じる式の変異は切替 DLL に載り、活性化すると結果が変わること</summary>
    /// <param name="body">変異する式を持つ member の本体</param>
    /// <param name="replacement">対象の変異の置換</param>
    /// <param name="original">元の結果</param>
    /// <param name="mutated">変異の結果</param>
    [Test]
    [Arguments(
        "Enumerable.Empty<object>().Any(o => o is string s && s.Length > 0)",
        "Enumerable.Empty<object>().All(o => o is string s && s.Length > 0)",
        false,
        true
    )]
    [Arguments(
        "(object)\"abc\" switch { string { Length: > 3 } s => s != null, _ => false }",
        ">= 3",
        false,
        true
    )]
    public async Task Variables_closed_in_the_expression_run_in_the_shared_assembly(
        string body,
        string replacement,
        bool original,
        bool mutated
    )
    {
        var source =
            $"using System.Linq; public static class C {{ public static bool M() => {body}; }}";
        var id = Snippet
            .Collect(source)
            .Select((candidate, index) => (candidate, index))
            .Single(pair => pair.candidate.ReplacementText == replacement)
            .index;
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var run = assembly.GetType("C")!.GetMethod("M")!.CreateDelegate<Func<bool>>();
        var activate = assembly
            .GetType("MutationInjected.MutantSwitch")!
            .GetMethod("Activate")!
            .CreateDelegate<Action<int, long>>();

        await Assert.That(run()).IsEqualTo(original);
        activate(id, long.MaxValue);
        await Assert.That(run()).IsEqualTo(mutated);
    }

    /// <summary>宣言が式の外から見える変異は、捨てずに単体のソースの経路へ回すこと</summary>
    /// <param name="body">変異する式を持つ member の本体</param>
    /// <param name="operatorName">候補を生成する演算子</param>
    /// <param name="replacement">対象の変異の置換</param>
    [Test]
    [Arguments("o is P { X: > 0 and < 9 } p && p.X > 1", "BinaryPatternMutator", "> 0 or < 9")]
    [Arguments(
        "Enumerable.Empty<int>().Any(int.TryParse(\"1\", out var n) ? x => x == n : x => x == 0)",
        "LinqMethodMutator",
        "Enumerable.Empty<int>().All(int.TryParse(\"1\", out var n) ? x => x == n : x => x == 0)"
    )]
    [Arguments("o is not P p", "IsPatternNegationMutator", "o is P p")]
    public async Task Variables_visible_outside_the_expression_are_routed_to_a_source_edit(
        string body,
        string operatorName,
        string replacement
    )
    {
        var (tree, model) = Snippet.Parse(
            $"using System.Linq; record P(int X); class C {{ bool M(object o) => {body}; }}"
        );
        List<MutationCandidate> sourceOnly = [];
        var woven = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            CandidateCollector.OperatorsFor([operatorName]),
            MutationPolicy.Everything,
            sourceOnly
        );

        await Assert
            .That(sourceOnly.Select(candidate => candidate.ReplacementText))
            .IsEquivalentTo([replacement]);
        await Assert.That(woven).IsEmpty();
    }
}
