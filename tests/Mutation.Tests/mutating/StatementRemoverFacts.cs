using System.Reflection;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>ジャンプ文一件の除去による実行結果の差の検査</summary>
public sealed class StatementRemoverFacts
{
    /// <summary>文ごとの除去で観測する制御フローの断片</summary>
    private const string Source = """
        public static class C
        {
            public static int Jump()
            {
                int sum = 0;
                foreach (var x in new[] { 3, 0, 8 })
                {
                    if (x >= 0)
                        if (x == 0) break;
                        else sum += x;
                }
                return sum;
            }

            private static System.Collections.Generic.IEnumerable<int> Stream(int x)
            {
                yield return x;
                yield break;
            }

            private static System.Collections.Generic.IEnumerable<int> MaybeStream(bool stop)
            {
                if (stop) yield break;
                yield return 19;
            }

            public static int Count() => System.Linq.Enumerable.Count(Stream(19));
            public static int CountAfterStop() => System.Linq.Enumerable.Count(MaybeStream(true));

            private static int Guard(bool rejected, int x)
            {
                if (rejected) throw new System.InvalidOperationException();
                return x;
            }

            public static int Guarded()
            {
                try { return Guard(true, 8); }
                catch (System.InvalidOperationException) { return -1; }
            }

            public static int Skip()
            {
                int sum = 0;
                for (var i = 0; i < 4; i++)
                {
                    if (i == 1) continue;
                    sum += i;
                }
                return sum;
            }

            private static int counter;

            private static void Bump(bool stop)
            {
                if (stop) return;
                counter++;
            }

            public static int Bumped()
            {
                counter = 0;
                Bump(true);
                return counter;
            }
        }
        """;

    /// <summary>単体編集と schemata で同じジャンプ文だけを除去した場合の結果</summary>
    /// <param name="original">除去する元の文</param>
    /// <param name="before">編集の位置を特定する元のテキスト</param>
    /// <param name="after">同じ位置に残すテキスト</param>
    /// <param name="witness">差を観測する公開メソッド名</param>
    /// <param name="baseline">除去が無効な場合の結果</param>
    /// <param name="mutated">除去した場合の結果</param>
    [Test]
    [Arguments("break;", "if (x == 0) break;", "if (x == 0) {}", "Jump", 3, 11)]
    [Arguments("yield return x;", "        yield return x;\n", "", "Count", 1, 0)]
    [Arguments("yield break;", "if (stop) yield break;", "if (stop) {}", "CountAfterStop", 0, 1)]
    [Arguments(
        "throw new System.InvalidOperationException();",
        "throw new System.InvalidOperationException();",
        "{}",
        "Guarded",
        -1,
        8
    )]
    [Arguments("continue;", "if (i == 1) continue;", "if (i == 1) {}", "Skip", 5, 6)]
    [Arguments("return;", "if (stop) return;", "if (stop) {}", "Bumped", 0, 1)]
    public async Task A_single_jump_omission_changes_only_its_path(
        string original,
        string before,
        string after,
        string witness,
        int baseline,
        int mutated
    )
    {
        var (tree, model) = Snippet.Parse(Source);
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything
        );
        var (id, candidate) = candidates
            .Select((candidate, id) => (id, candidate))
            .Single(pair =>
                pair.candidate.OperatorName == nameof(StatementRemover)
                && pair.candidate.Target.ToString() == original
            );
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var edited = Source[..patch.Start] + patch.Text + Source[patch.End..];
        await Assert
            .That(edited)
            .IsEqualTo(Source.Replace(before, after, StringComparison.Ordinal));
        await Assert
            .That(Snippet.Inspect(model.Compilation, item => Run(item, witness)))
            .IsEqualTo(baseline);
        await Assert
            .That(
                Snippet.Inspect(Snippet.Parse(edited).Model.Compilation, item => Run(item, witness))
            )
            .IsEqualTo(mutated);

        var (assembly, _) = Snippet.EmitWithSchemata(Source);
        await Assert.That(Run(assembly, witness)).IsEqualTo(baseline);
        assembly
            .GetType("MutationInjected.MutantSwitch")!
            .GetMethod("Activate")!
            .Invoke(null, [id, long.MaxValue]);
        await Assert.That(Run(assembly, witness)).IsEqualTo(mutated);
    }

    /// <summary>対象メソッドを実行した結果の観測</summary>
    /// <param name="assembly">対照か変異後の assembly</param>
    /// <param name="method">クラス C の公開 static メソッド名</param>
    /// <returns>ジャンプ文の有無を観測する整数の結果</returns>
    private static int Run(Assembly assembly, string method) =>
        (int)assembly.GetType("C")!.GetMethod(method)!.Invoke(null, [])!;
}
