using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>複数 suite を束ねた結果の位置、欠けた suite、所要、検出行列の証拠の検査</summary>
public sealed class SuiteAggregationEvidenceFacts
{
    /// <summary>束ねた結果を組の先頭の suite の位置に置き、組の間にある対象の前に並べること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_merged_result_takes_the_place_of_the_first_member()
    {
        var run = SuiteAggregation.Merge(
            new MutationRunResult(
                [
                    new TargetOutcome.Completed(
                        SuiteAggregationFacts.Suite("Unit", 4, new MutantVerdict.Survived())
                    ),
                    new TargetOutcome.Completed(
                        SuiteAggregationFacts.Suite("Alone", 2, new MutantVerdict.Survived())
                    ),
                    new TargetOutcome.Completed(
                        SuiteAggregationFacts.Suite("Integration", 6, new MutantVerdict.Survived())
                    ),
                ],
                new PhaseTimings(0, 0, 0, 0, 0, 0)
            ),
            [new SuiteGroup("Target", [0, 2])]
        );

        await Assert
            .That(run.Outcomes.Select(outcome => outcome.Name).SequenceEqual(["Target", "Alone"]))
            .IsTrue();
    }

    /// <summary>compile の分からない suite が組にあれば、残る一つの suite の生存を確定せず、欠けた suite として名指すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_suite_with_an_unknown_compile_keeps_the_other_suite_from_settling()
    {
        var unknown = SuiteAggregationFacts.Suite(
            "Integration",
            6,
            new MutantVerdict.Survived()
        ) with
        {
            Subject = null,
        };

        var run = SuiteAggregationFacts.Merge(
            SuiteAggregationFacts.Suite("Unit", 4, new MutantVerdict.Survived()),
            unknown
        );

        var merged = ((TargetOutcome.Completed)run.Outcomes[0]).Result;
        var cause = (UnjudgedCause.SuitesIncomplete)
            ((MutantVerdict.Unjudged)merged.Verdicts.Values.Single()).Cause;
        await Assert.That(cause.Suites.Single()).IsEqualTo("Integration");
    }

    /// <summary>束ねた結果が、suite の所要と worker の再起動を足し、どれかの suite で static 文脈にある変異を static 文脈とすること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_merged_result_sums_the_costs_and_keeps_a_static_context()
    {
        var unit = SuiteAggregationFacts.Suite("Unit", 4, new MutantVerdict.Survived()) with
        {
            Timings = new(1, 2, 3, 4),
            WorkerRestarts = 1,
        };
        var integration = SuiteAggregationFacts.Suite(
            "Integration",
            6,
            new MutantVerdict.Survived()
        ) with
        {
            Mutants = [FakePipeline.MutantOf(6) with { InStaticContext = true }],
            Timings = new(10, 20, 30, 40),
            WorkerRestarts = 2,
        };

        var merged = SuiteAggregationFacts.Merge(unit, integration).Completed.Single();

        await Assert.That(merged.Timings).IsEqualTo(new TargetTimings(11, 22, 33, 44));
        await Assert.That(merged.WorkerRestarts).IsEqualTo(3);
        await Assert.That(merged.Mutants.Single().InStaticContext).IsTrue();
    }

    /// <summary>束ねた行が、各 suite の未実行のテストを通し番号で持ち、行の欠けた suite と最終応答の欠けを引き継ぎ、テストを suite の名前で修飾した通し番号で並べること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_merged_row_carries_every_gap_of_the_suite_rows()
    {
        var unit = SuiteAggregationFacts.Suite(
            "Unit",
            4,
            new MutantVerdict.Survived(),
            new DetectionRow([new(0)], [], [new(0)])
            {
                MissingFinal = true,
                MissingSuites = ["Nested"],
            }
        );
        var integration = SuiteAggregationFacts.Suite(
            "Integration",
            6,
            new MutantVerdict.Survived(),
            new DetectionRow([new(0)], [], [new(0)]) { MissingFinal = true }
        );
        unit = unit with
        {
            Tests =
            [
                unit.Tests[0],
                unit.Tests[0] with
                {
                    Index = new TestIndex(1),
                    Id = "other-uid",
                },
            ],
        };

        var merged = SuiteAggregationFacts
            .Merge(unit, integration, detectionMatrix: true)
            .Completed.Single();

        var row = merged.Detections.Values.Single();
        await Assert.That(row.NotRun.SequenceEqual([new TestIndex(0), new TestIndex(2)])).IsTrue();
        await Assert.That(row.MissingSuites).IsEquivalentTo(["Nested"]);
        await Assert.That(row.MissingFinal).IsTrue();
        await Assert
            .That(merged.Tests.Select(test => test.Index.Value).SequenceEqual([0, 1, 2]))
            .IsTrue();
        await Assert.That(merged.Tests[0].DisplayName).IsEqualTo("Unit: identical display name");
    }
}
