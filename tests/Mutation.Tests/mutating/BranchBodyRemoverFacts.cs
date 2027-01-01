using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>複合分岐の削除が条件式の置換や反対側の枝の実行にならないことの検査</summary>
public sealed class BranchBodyRemoverFacts
{
    /// <summary>条件の評価回数と戻り値(削除されなかった枝の作用を含む値)</summary>
    /// <param name="flag">条件式の戻り値</param>
    /// <param name="withoutThen">真の枝を除いた結果</param>
    /// <param name="withoutElse">偽の枝を除いた結果</param>
    [Test]
    [Arguments(true, 1, 12)]
    [Arguments(false, 101, 1)]
    public async Task Omitting_one_arm_preserves_the_condition_side_effect_and_other_arm(
        bool flag,
        int withoutThen,
        int withoutElse
    )
    {
        const string source = """
            public static class C { public static int Run(bool flag) {
                int count = 0;
                bool Check() { count++; return flag; }
                if (Check()) { count += 10; count++; } else { count += 90; count += 10; }
                return count;
            }}
            """;
        var (tree, model) = Snippet.Parse(source);
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            [new BranchBodyRemover()],
            MutationPolicy.Everything
        );
        var outcomes = candidates
            .Select(m =>
                Snippet.Inspect(
                    Snippet.Parse(CandidatePatch.Source(m)).Model.Compilation,
                    assembly => (int)assembly.GetType("C")!.GetMethod("Run")!.Invoke(null, [flag])!
                )
            )
            .ToArray();
        await Assert.That(outcomes).IsEquivalentTo([withoutThen, withoutElse]);
    }

    /// <summary>編集後に実行形式や確定代入を保てない枝の除外</summary>
    /// <param name="member">不成立の削除を含むメソッド</param>
    [Test]
    [Arguments("static void F(bool flag, out int n) { if (flag) { n = 4; n++; } else n = 0; }")]
    [Arguments(
        "static System.Collections.Generic.IEnumerable<int> F(bool flag) { if (flag) { yield return 1; yield break; } }"
    )]
    public async Task A_required_assignment_or_iterator_cannot_be_removed(string member)
    {
        var (tree, model) = Snippet.Parse("class C { " + member + " }");
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            [new BranchBodyRemover()],
            MutationPolicy.Everything
        );
        await Assert.That(candidates).IsEmpty();
    }
}
