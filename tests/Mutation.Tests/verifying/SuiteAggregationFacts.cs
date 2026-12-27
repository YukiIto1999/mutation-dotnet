using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>同じ compile と変異を複数 suite で検査したときの判定と報告の契約</summary>
public sealed class SuiteAggregationFacts
{
    /// <summary>全 suite が検査する compile の記録</summary>
    private static readonly CscInvocation Subject = new(
        "/work/Target.csproj",
        ["/define:NET10_0"],
        "/work/obj/net10.0/Target.dll"
    );

    /// <summary>一方の suite の検出が他方の未判定を隠さない走行</summary>
    [Test]
    public async Task A_kill_is_one_fault_and_preserves_incomplete_suite_results()
    {
        var first = Suite("Unit", 4, new MutantVerdict.Killed("shared-uid"));
        var second = Suite(
            "Integration",
            6,
            new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("crash"))
        );
        var run = Merge(first, second);
        var target = run.Completed.Single();

        await Assert.That(target.Mutants.Count).IsEqualTo(1);
        await Assert
            .That(target.Verdicts.Values.Single())
            .IsEqualTo(new MutantVerdict.Killed("Unit/shared-uid"));
        await Assert
            .That(target.Tests.Select(t => t.Id ?? "").ToArray())
            .IsEquivalentTo(["Unit/shared-uid", "Integration/shared-uid"]);
        await Assert.That(target.Suites[0].Tests.Single().Id).IsEqualTo("shared-uid");
        await Assert.That(run.DetectedCount).IsEqualTo(1);
        await Assert.That(run.IsComplete).IsFalse();
        await Assert.That(run.IncompleteSuites.Single().Name).IsEqualTo("Integration");
    }

    /// <summary>全 suite の被覆なしだけが被覆なしになり全 suite の確定した非検出の組が生存になる検査</summary>
    [Test]
    public async Task No_coverage_requires_all_suites_and_survival_requires_all_verdicts()
    {
        var first = Suite("Unit", 4, new MutantVerdict.NoCoverage());
        var second = Suite("Integration", 6, new MutantVerdict.NoCoverage());
        var uncovered = Merge(first, second);
        var survived = Merge(
            first,
            second with
            {
                Verdicts = new Dictionary<MutantId, MutantVerdict>
                {
                    [new MutantId(6)] = new MutantVerdict.Survived(),
                },
            }
        );

        await Assert
            .That(uncovered.Completed.Single().Verdicts.Values.Single() is MutantVerdict.NoCoverage)
            .IsTrue();
        await Assert
            .That(survived.Completed.Single().Verdicts.Values.Single() is MutantVerdict.Survived)
            .IsTrue();
        await Assert.That(survived.UndetectedCount).IsEqualTo(1);
    }

    /// <summary>失敗した suite を残し未検証の変異を生存や被覆なしと判定しない検査</summary>
    [Test]
    public async Task A_failed_suite_blocks_survival_but_does_not_erase_the_other_suite()
    {
        var first = Suite("Unit", 4, new MutantVerdict.Survived());
        var failure = new TargetOutcome.Failed(
            "Integration",
            new PipelineFailure.WorkerFailed("crash"),
            0
        );
        var run = SuiteAggregation.Merge(
            new MutationRunResult(
                [new TargetOutcome.Completed(first), failure],
                new PhaseTimings(0, 0, 0, 0, 0, 0)
            )
            {
                DetectionMatrixRequested = true,
            },
            [new SuiteGroup("Target", [0, 1])]
        );
        var target = run.Completed.Single();

        await Assert.That(run.Failures.Single()).IsEqualTo(failure);
        await Assert.That(target.Suites.Single()).IsEqualTo(first);
        await Assert
            .That(
                target.Verdicts.Values.Single()
                    is MutantVerdict.Unjudged { Cause: UnjudgedCause.SuitesIncomplete }
            )
            .IsTrue();
        await Assert
            .That(target.Detections.Values.Single().MissingSuites)
            .IsEquivalentTo(["Unit", "Integration"]);
    }

    /// <summary>同じ出力名でも compiler 引数が異なる compile は一つに束ねない検査</summary>
    [Test]
    public async Task Distinct_compiles_do_not_share_verdicts()
    {
        var first = Suite("Unit", 4, new MutantVerdict.Killed("shared-uid"));
        var second = Suite("Integration", 6, new MutantVerdict.Survived()) with
        {
            Subject = Subject with { Arguments = ["/define:NET9_0"] },
        };

        var run = Merge(first, second);

        await Assert.That(run.Completed.ToArray()).IsEquivalentTo([first, second]);
        await Assert.That(run.Score).IsEqualTo(0.5);
    }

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

    /// <summary>組に入らない対象の帰結を、束ねた結果の後にもそのまま残すこと</summary>
    [Test]
    public async Task A_target_outside_every_group_keeps_its_outcome()
    {
        var alone = new TargetOutcome.Completed(Suite("Alone", 2, new MutantVerdict.Survived()));
        var run = SuiteAggregation.Merge(
            new MutationRunResult(
                [
                    new TargetOutcome.Completed(
                        Suite("Unit", 4, new MutantVerdict.Killed("shared-uid"))
                    ),
                    new TargetOutcome.Completed(
                        Suite("Integration", 6, new MutantVerdict.Survived())
                    ),
                    alone,
                ],
                new PhaseTimings(0, 0, 0, 0, 0, 0)
            ),
            [new SuiteGroup("Target", [0, 1])]
        );

        await Assert
            .That(run.Outcomes.Select(outcome => outcome.Name).SequenceEqual(["Target", "Alone"]))
            .IsTrue();
        await Assert.That(run.Outcomes[1]).IsEqualTo(alone);
    }

    /// <summary>一つの suite の中で見分けられない二件の変異は、片方の判定を採らずその suite を未判定に数えること</summary>
    [Test]
    public async Task Indistinguishable_mutants_in_a_suite_leave_the_verdict_open()
    {
        var ambiguous = Suite("Unit", 4, new MutantVerdict.Survived()) with
        {
            Mutants = [FakePipeline.MutantOf(4), FakePipeline.MutantOf(5)],
            Verdicts = new Dictionary<MutantId, MutantVerdict>
            {
                [new MutantId(4)] = new MutantVerdict.Survived(),
                [new MutantId(5)] = new MutantVerdict.Killed("shared-uid"),
            },
        };

        var verdict = Merge(ambiguous, Suite("Integration", 6, new MutantVerdict.Survived()))
            .Completed.Single()
            .Verdicts.Values.Single();

        var cause = (UnjudgedCause.SuitesIncomplete)((MutantVerdict.Unjudged)verdict).Cause;
        await Assert.That(cause.Suites.Single()).IsEqualTo("Unit");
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

    /// <summary>同じ変異を異なる連番で観測した一件の結果</summary>
    internal static TargetResult Suite(
        string name,
        int id,
        MutantVerdict verdict,
        DetectionRow? row = null
    )
    {
        var mutant = FakePipeline.MutantOf(id);
        return FakePipeline.RebuiltResult(name, [mutant]) with
        {
            Subject = Subject with { Arguments = [.. Subject.Arguments] },
            Verdicts = new Dictionary<MutantId, MutantVerdict> { [mutant.Id] = verdict },
            Tests = [new TestCaseInfo(new TestIndex(0), "identical display name", 1, "shared-uid")],
            Detections = row is null
                ? new Dictionary<MutantId, DetectionRow>()
                : new Dictionary<MutantId, DetectionRow> { [mutant.Id] = row },
        };
    }

    /// <summary>二件の suite を同じ compile の候補として束ねる検査入口</summary>
    internal static MutationRunResult Merge(
        TargetResult a,
        TargetResult b,
        bool detectionMatrix = false
    ) =>
        SuiteAggregation.Merge(
            new MutationRunResult(
                [new TargetOutcome.Completed(a), new TargetOutcome.Completed(b)],
                new PhaseTimings(0, 0, 0, 0, 0, 0)
            )
            {
                DetectionMatrixRequested = detectionMatrix,
            },
            [new SuiteGroup("Target", [0, 1])]
        );
}
