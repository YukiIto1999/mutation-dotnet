using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>生成する変異を絞る指定ごとに、保存と変異 assembly の置き場が分かれることの検査</summary>
public sealed class RunLayoutFacts
{
    private static readonly MutationSelection Whole = new([], null, false, [], []);

    /// <summary>指定の無い全量の実行は、出力先の直下の work と mutated に置き、テストの成果物は対象の work の下に置くこと</summary>
    /// <returns>非同期検査</returns>
    [Test]
    public async Task A_run_without_narrowing_options_keeps_the_output_root()
    {
        var layout = new RunLayout("/out", Whole).For("Calc");

        await Assert
            .That(layout.SnapshotPath)
            .IsEqualTo(Path.Combine("/out", "work", "Calc", "snapshot.json"));
        await Assert
            .That(layout.MutatedDirectory)
            .IsEqualTo(Path.Combine("/out", "mutated", "Calc"));
        await Assert
            .That(layout.TestResultsDirectory)
            .IsEqualTo(Path.Combine("/out", "work", "Calc", "test-results"));
    }

    /// <summary>差分運用の実行は since の下に、file を絞る実行は selections の下の指定ごとの置き場に置き、空の基点は全量の実行と同じ置き場を使うこと</summary>
    /// <param name="since">差分の基点</param>
    /// <param name="pattern">変異を生成する file の glob。空なら絞らない</param>
    /// <param name="root">対象の中間物の置き場が始まる directory</param>
    /// <returns>非同期検査</returns>
    [Test]
    [Arguments("base", "", "/out/since/work/Calc")]
    [Arguments("", "", "/out/work/Calc")]
    [Arguments(null, "Calc.cs", "/out/selections/")]
    public async Task A_since_run_and_a_narrowed_run_use_their_own_roots(
        string? since,
        string pattern,
        string root
    )
    {
        var selection = Whole with
        {
            SinceRef = since,
            MutatePatterns = pattern.Length == 0 ? [] : [pattern],
        };

        var layout = new RunLayout("/out", selection).For("Calc");

        await Assert.That(layout.WorkDirectory).StartsWith(root);
    }

    /// <summary>file、演算子、method の指定ごとに、全量とも互いとも違う置き場を使うこと</summary>
    /// <returns>非同期検査</returns>
    [Test]
    public async Task Each_narrowing_option_gets_its_own_snapshot_and_mutated_directory()
    {
        MutationSelection[] selections =
        [
            Whole,
            Whole with
            {
                MutatePatterns = ["Calc.cs"],
            },
            Whole with
            {
                MutatePatterns = ["Other.cs"],
            },
            Whole with
            {
                IgnoredOperators = ["BinaryOperatorMutator"],
            },
            Whole with
            {
                IgnoredMethods = ["Log"],
            },
            Whole with
            {
                Operators = ["BinaryOperatorMutator"],
            },
        ];

        var layouts = selections
            .Select(selection => new RunLayout("/out", selection).For("Calc"))
            .ToArray();

        await Assert
            .That(layouts.Select(layout => layout.SnapshotPath).Distinct().Count())
            .IsEqualTo(selections.Length);
        await Assert
            .That(layouts.Select(layout => layout.MutatedDirectory).Distinct().Count())
            .IsEqualTo(selections.Length);
    }

    /// <summary>同じ演算子と method の集合を別の順に並べた指定は、同じ置き場を再利用すること</summary>
    /// <returns>非同期検査</returns>
    [Test]
    public async Task Reordered_operator_and_method_names_share_the_same_snapshot()
    {
        var first = Whole with { IgnoredOperators = ["A", "B"], IgnoredMethods = ["Log", "Trace"] };
        var second = Whole with
        {
            IgnoredOperators = ["B", "A", "B"],
            IgnoredMethods = ["Trace", "Log"],
        };

        await Assert
            .That(new RunLayout("/out", second).For("Calc").SnapshotPath)
            .IsEqualTo(new RunLayout("/out", first).For("Calc").SnapshotPath);
    }

    /// <summary>除外の glob は順に効くので、並びが違う file の指定は別の置き場を使うこと</summary>
    /// <returns>非同期検査</returns>
    [Test]
    public async Task Reordered_mutate_patterns_use_distinct_snapshots()
    {
        var first = Whole with { MutatePatterns = ["*.cs", "!Gen.cs"] };
        var second = Whole with { MutatePatterns = ["!Gen.cs", "*.cs"] };

        await Assert
            .That(new RunLayout("/out", second).For("Calc").SnapshotPath)
            .IsNotEqualTo(new RunLayout("/out", first).For("Calc").SnapshotPath);
    }
}
