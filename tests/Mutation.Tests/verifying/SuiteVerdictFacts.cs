using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>複数の suite の判定の組から決まる一つの判定と判定に至らない理由の検査</summary>
public sealed class SuiteVerdictFacts
{
    /// <summary>候補外の判定は全 suite で揃ったときだけ採り揃わなければ候補外とした suite を示して未判定に残すこと</summary>
    [Test]
    public async Task An_exclusion_is_a_verdict_only_when_every_suite_agrees()
    {
        var survived = new MutantVerdict.Survived();

        await Assert
            .That(
                Decide(
                    new MutantVerdict.CompileError("CS0001"),
                    new MutantVerdict.CompileError("CS0001")
                )
            )
            .IsEqualTo("CompileError");
        await Assert
            .That(Decide(new MutantVerdict.CompileError("CS0001"), survived))
            .IsEqualTo("SuitesIncomplete Unit");
        await Assert
            .That(Decide(survived, new MutantVerdict.CompileError("CS0001")))
            .IsEqualTo("SuitesIncomplete Integration");
        await Assert
            .That(Decide(new MutantVerdict.Ignored(), new MutantVerdict.Ignored()))
            .IsEqualTo("Ignored");
        await Assert
            .That(Decide(new MutantVerdict.Ignored(), survived))
            .IsEqualTo("SuitesIncomplete Unit");
        await Assert
            .That(Decide(new MutantVerdict.Ignored(), new MutantVerdict.CompileError("CS0001")))
            .IsEqualTo("SuitesIncomplete Unit,Integration");
    }

    /// <summary>一つの suite の時間超過は他の suite が検出しなくても超えた上限の記述ごと検出に数えること</summary>
    [Test]
    public async Task One_suites_timeout_outweighs_survival_and_missing_coverage()
    {
        await Assert
            .That(Decide(new MutantVerdict.TimedOut(), new MutantVerdict.Survived()))
            .IsEqualTo("TimedOut");
        await Assert
            .That(Decide(new MutantVerdict.NoCoverage(), new MutantVerdict.TimedOut()))
            .IsEqualTo("TimedOut");
        var bloated = new MutantVerdict.TimedOut("used more than 2048 MiB");
        await Assert.That(Merged(new MutantVerdict.Survived(), bloated)).IsEqualTo(bloated);
    }

    /// <summary>判定に至らない理由は走行の中断・未実行の順に優先し欠けた suite が一つならその理由になりそれ以外は欠けた suite の名前になること</summary>
    [Test]
    public async Task The_cause_of_an_open_verdict_is_the_most_specific_one_known()
    {
        var crashed = Unjudged(new UnjudgedCause.RunnerFailure("crash"));
        var notRun = Unjudged(new UnjudgedCause.NotRun());
        var interrupted = Unjudged(new UnjudgedCause.Interrupted());

        await Assert.That(Decide(notRun, interrupted)).IsEqualTo("Interrupted");
        await Assert.That(Decide(crashed, interrupted)).IsEqualTo("Interrupted");
        await Assert.That(Decide(crashed, notRun)).IsEqualTo("NotRun");
        await Assert.That(Decide(new MutantVerdict.Survived(), crashed)).IsEqualTo("RunnerFailure");
        await Assert.That(Decide(crashed, crashed)).IsEqualTo("SuitesIncomplete Unit,Integration");
        await Assert.That(Decide(crashed, null)).IsEqualTo("SuitesIncomplete Unit,Integration");
        await Assert
            .That(Decide(new MutantVerdict.Survived(), null))
            .IsEqualTo("SuitesIncomplete Integration");
    }

    /// <summary>テストを走らせずに決まる判定は検出行列の行が無くても行列を不完全にしないこと</summary>
    [Test]
    public async Task Verdicts_settled_without_running_tests_need_no_matrix_row()
    {
        foreach (
            var verdict in new MutantVerdict[]
            {
                new MutantVerdict.NoCoverage(),
                new MutantVerdict.Ignored(),
                new MutantVerdict.CompileError(),
            }
        )
        {
            var run = new MutationRunResult(
                [new TargetOutcome.Completed(SuiteAggregationFacts.Suite("Unit", 1, verdict))],
                new(0, 0, 0, 0, 0, 0)
            )
            {
                DetectionMatrixRequested = true,
            };

            await Assert.That(run.IncompleteSuiteMatrices).IsEmpty();
        }
    }

    /// <summary>
    /// 二件の suite の判定から決まる判定の名前
    /// 判定に至らないときの理由と欠けた suite の名前
    /// </summary>
    /// <param name="unit">先の suite の判定</param>
    /// <param name="integration">後の suite の判定(その suite が変異を生成していなければ不在)</param>
    private static string Decide(MutantVerdict unit, MutantVerdict? integration)
    {
        var second = SuiteAggregationFacts.Suite(
            "Integration",
            6,
            integration ?? new MutantVerdict.Survived()
        );
        if (integration is null)
        {
            second = second with
            {
                Mutants = [],
                Verdicts = new Dictionary<MutantId, MutantVerdict>(),
            };
        }

        return Verdict(SuiteAggregationFacts.Suite("Unit", 4, unit), second) switch
        {
            MutantVerdict.Unjudged { Cause: UnjudgedCause.SuitesIncomplete missing } =>
                $"SuitesIncomplete {string.Join(',', missing.Suites)}",
            MutantVerdict.Unjudged open => open.Cause.GetType().Name,
            var verdict => verdict.GetType().Name,
        };
    }

    /// <summary>両方の suite が生成した変異について二件の判定から決まる判定</summary>
    private static MutantVerdict Merged(MutantVerdict unit, MutantVerdict integration) =>
        Verdict(
            SuiteAggregationFacts.Suite("Unit", 4, unit),
            SuiteAggregationFacts.Suite("Integration", 6, integration)
        );

    private static MutantVerdict Verdict(TargetResult first, TargetResult second) =>
        SuiteAggregationFacts.Merge(first, second).Completed.Single().Verdicts.Values.Single();

    private static MutantVerdict.Unjudged Unjudged(UnjudgedCause cause) => new(cause);
}
