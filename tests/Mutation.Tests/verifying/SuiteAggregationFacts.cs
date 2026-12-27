using Mutation.Domain;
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
