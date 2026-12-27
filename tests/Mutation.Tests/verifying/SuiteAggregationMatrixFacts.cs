using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;
using static Mutation.Tests.SuiteAggregationFacts;

namespace Mutation.Tests;

/// <summary>同じ compile と変異を複数 suite で検査したときの、束ねた検出行列の行と報告のテスト参照の契約</summary>
public sealed class SuiteAggregationMatrixFacts
{
    /// <summary>行を集約した報告が両 suite のテストを別々に識別し raw UID を個別の報告へ保存する検査</summary>
    [Test]
    public async Task Matrix_uses_distinct_test_references_and_preserves_raw_suite_ids()
    {
        var a = Suite(
            "Unit",
            4,
            new MutantVerdict.Killed("shared-uid"),
            new DetectionRow([new(0)], [new(0)], [])
        );
        var b = Suite(
            "Integration",
            6,
            new MutantVerdict.Survived(),
            new DetectionRow([new(0)], [], [])
        );
        var run = Merge(a, b, detectionMatrix: true);
        var row = run.Completed.Single().Detections.Values.Single();
        await Assert.That(row.Planned).IsEquivalentTo([new TestIndex(0), new TestIndex(1)]);
        await Assert.That(row.Failed.Single()).IsEqualTo(new TestIndex(0));
        await Assert.That(row.IsComplete).IsTrue();
        var output = Directory.CreateTempSubdirectory("mutation-suite-report");
        try
        {
            ReportBundle.Write(run, "/work", output.FullName);
            using var aggregate = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(output.FullName, "mutation-report.json"))
            );
            using var suites = JsonDocument.Parse(
                await File.ReadAllTextAsync(
                    Path.Combine(output.FullName, "suite-mutation-report.json")
                )
            );
            var mutant = aggregate
                .RootElement.GetProperty("files")
                .GetProperty("Target.cs")
                .GetProperty("mutants")[0];
            var killer = mutant.GetProperty("killedBy")[0].GetString();
            var unit = aggregate
                .RootElement.GetProperty("testFiles")
                .GetProperty("Target")
                .GetProperty("tests")[0];
            var raw = suites
                .RootElement.GetProperty("testFiles")
                .GetProperty("Unit")
                .GetProperty("tests")[0];

            await Assert.That(killer).IsEqualTo(unit.GetProperty("id").GetString());
            await Assert.That(unit.TryGetProperty("runtimeId", out _)).IsFalse();
            await Assert.That(raw.GetProperty("runtimeId").GetString()).IsEqualTo("shared-uid");
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    /// <summary>ある suite の失敗を変異に帰属できなければ、別の suite の有効な検出と一緒に報告しないこと</summary>
    [Test]
    public async Task Unattributed_failures_are_not_killers_of_another_suites_mutant()
    {
        var failures = new DetectionRow([new(0)], [new(0)], []);
        var actual = Suite("Unit", 4, new MutantVerdict.Killed("shared-uid"), failures);
        var unknown = Suite(
            "Integration",
            6,
            new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("unreached")),
            failures
        );
        var row = Merge(actual, unknown, detectionMatrix: true)
            .Completed.Single()
            .Detections.Values.Single();
        await Assert.That(row.Failed.Single()).IsEqualTo(new TestIndex(0));
        await Assert.That(row.MissingSuites.Single()).IsEqualTo("Integration");
    }

    /// <summary>既知の kill が未取得の行を完了にしない検査</summary>
    [Test]
    public async Task A_witness_does_not_invent_a_missing_matrix_row()
    {
        var a = Suite(
            "Unit",
            4,
            new MutantVerdict.Killed("shared-uid"),
            new DetectionRow([new(0)], [new(0)], [])
        );
        var b = Suite("Integration", 6, new MutantVerdict.Survived());
        var run = Merge(a, b, detectionMatrix: true);
        var row = run.Completed.Single().Detections.Values.Single();

        await Assert.That(run.DetectedCount).IsEqualTo(1);
        await Assert.That(row.Planned.Single()).IsEqualTo(new TestIndex(0));
        await Assert.That(row.MissingSuites.Single()).IsEqualTo("Integration");
        await Assert.That(run.IsComplete).IsFalse();
    }

    /// <summary>単独の suite の時間超過は判定を確定しても、不在の行や未観測セルを確定しない検査</summary>
    [Test]
    public async Task Timeout_is_a_verdict_but_not_a_completed_detection_matrix()
    {
        var partial = new DetectionRow([new(0)], [], [new(0)]);
        foreach (var row in new DetectionRow?[] { partial, null })
        {
            var target = Suite("Async", 1, new MutantVerdict.TimedOut(), row);
            var verdictOnly = new MutationRunResult(
                [new TargetOutcome.Completed(target)],
                new(0, 0, 0, 0, 0, 0)
            );
            var matrix = verdictOnly with { DetectionMatrixRequested = true };
            await Assert.That(verdictOnly.IsComplete).IsTrue();
            await Assert.That(matrix.IsComplete).IsFalse();
            await Assert.That(matrix.IncompleteSuiteMatrices.Single().Name).IsEqualTo("Async");
            await Assert.That(matrix.DetectedCount).IsEqualTo(1);
            await Assert.That(matrix.UnjudgedCount).IsEqualTo(0);
        }
    }

    /// <summary>計画したテストと途中で終わった実行の観測が、束ねた後の通し番号でテストを指すこと</summary>
    [Test]
    public async Task Rows_and_interrupted_runs_refer_to_the_merged_test_numbers()
    {
        var interrupted = new DetectionRow([new(0), new(1)], [], [])
        {
            InterruptedRuns = [new InterruptedMatrixRun(Guid.Empty, [new(0)], [new(1)])],
        };
        var second = Suite("Integration", 6, new MutantVerdict.Survived(), interrupted);
        second = second with
        {
            Tests =
            [
                second.Tests[0],
                second.Tests[0] with
                {
                    Index = new TestIndex(1),
                    Id = "other-uid",
                },
            ],
        };

        var row = Merge(
            Suite("Unit", 4, new MutantVerdict.Survived(), new DetectionRow([new(0)], [], [])),
            second,
            detectionMatrix: true
        )
            .Completed.Single()
            .Detections.Values.Single();

        await Assert
            .That(row.Planned.SequenceEqual([new TestIndex(0), new TestIndex(1), new TestIndex(2)]))
            .IsTrue();
        await Assert.That(row.InterruptedRuns.Single().Passed.Single()).IsEqualTo(new TestIndex(1));
        await Assert.That(row.InterruptedRuns.Single().Failed.Single()).IsEqualTo(new TestIndex(2));
    }
}
