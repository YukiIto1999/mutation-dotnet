using Mutation.Domain;
using TUnit.Core;
using static Mutation.Tests.RunStateReports;

namespace Mutation.Tests;

/// <summary>判定を確定できなかった変異と走行の状態が、二つの報告にどう残るかの検査</summary>
public sealed class RunStateReportFacts
{
    /// <summary>取り消された走行が、Pending の変異に理由を添え、走行の状態を二つの報告へ残すこと</summary>
    /// <remarks>検出と、実行に至らなかったものと、途中だったものと、競合で遅れた未判定の対比</remarks>
    [Test]
    public async Task Interrupted_run_marks_unjudged_mutants_pending_and_records_its_state()
    {
        var verdicts = new MutantVerdict[]
        {
            new MutantVerdict.Killed("Calc.Add"),
            new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()),
            new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()),
            new MutantVerdict.Unjudged(new UnjudgedCause.ContendedTimeout(300_000)),
        };

        var (report, timings) = Written(Result(verdicts));

        var mutants = report
            .GetProperty("files")
            .GetProperty("src/A.cs")
            .GetProperty("mutants")
            .EnumerateArray()
            .ToArray();
        await Assert
            .That(mutants.Select(m => m.GetProperty("status").GetString()!).ToArray())
            .IsEquivalentTo(["Killed", "Pending", "Pending", "Pending"]);
        await Assert.That(mutants[0].TryGetProperty("statusReason", out _)).IsFalse();
        await Assert
            .That(mutants[1].GetProperty("statusReason").GetString())
            .IsEqualTo("Unjudged: the run stopped before this mutant was tested");
        await Assert
            .That(mutants[2].GetProperty("statusReason").GetString())
            .IsEqualTo("Unjudged: the run stopped while this mutant was being tested");
        await Assert
            .That(mutants[3].GetProperty("statusReason").GetString())
            .IsEqualTo(
                "Unjudged: the tests timed out while the machine was too slow to trust the timeout (an unmutated control run did not finish within 300000 ms)"
            );
        await AssertRunAsync(
            report.GetProperty("run"),
            "interrupted",
            unjudged: 3,
            notRun: 1,
            interrupted: 1,
            contended: 1
        );
        await AssertRunAsync(
            timings.GetProperty("run"),
            "interrupted",
            unjudged: 3,
            notRun: 1,
            interrupted: 1,
            contended: 1
        );
        await Assert
            .That(
                timings
                    .GetProperty("counters")
                    .GetProperty("byStatus")
                    .GetProperty("Pending")
                    .GetInt32()
            )
            .IsEqualTo(3);
        await Assert
            .That(timings.GetProperty("counters").GetProperty("score").GetDouble())
            .IsEqualTo(1.0);
    }

    /// <summary>全件を判定した走行が completed と書かれ、未判定の内訳が零であること</summary>
    [Test]
    public async Task Completed_run_records_a_complete_state_without_pending_mutants()
    {
        var (report, timings) = Written(
            Result([new MutantVerdict.Killed("Calc.Add"), new MutantVerdict.Survived()])
        );

        await AssertRunAsync(
            report.GetProperty("run"),
            "completed",
            unjudged: 0,
            notRun: 0,
            interrupted: 0,
            contended: 0
        );
        await AssertRunAsync(
            timings.GetProperty("run"),
            "completed",
            unjudged: 0,
            notRun: 0,
            interrupted: 0,
            contended: 0
        );
        await Assert.That(report.GetProperty("run").GetProperty("complete").GetBoolean()).IsTrue();
        await Assert
            .That(
                timings
                    .GetProperty("counters")
                    .GetProperty("byStatus")
                    .TryGetProperty("Pending", out _)
            )
            .IsFalse();
    }

    /// <summary>test runner の失敗が、Pending と理由つきで報告に残り、検出に数えられず、score の母数に入らず、走行を unjudged にすること</summary>
    [Test]
    public async Task Runner_failure_is_reported_pending_with_its_reason_and_stays_out_of_the_score()
    {
        var verdicts = new MutantVerdict[]
        {
            new MutantVerdict.Killed("Calc.Add"),
            new MutantVerdict.Survived(),
            new MutantVerdict.Unjudged(
                new UnjudgedCause.RunnerFailure(
                    "the test host did not open: no host\n   at Host.Open()"
                )
            ),
        };

        var (report, timings) = Written(Result(verdicts));

        var mutants = report
            .GetProperty("files")
            .GetProperty("src/A.cs")
            .GetProperty("mutants")
            .EnumerateArray()
            .ToArray();
        await Assert
            .That(mutants.Select(m => m.GetProperty("status").GetString()!).ToArray())
            .IsEquivalentTo(["Killed", "Survived", "Pending"]);
        await Assert
            .That(mutants[2].GetProperty("statusReason").GetString())
            .IsEqualTo(
                "Unjudged: the test runner failed, so no test result exists for this mutant; it is not counted as detected (the test host did not open: no host)"
            );
        await AssertRunAsync(
            report.GetProperty("run"),
            "unjudged",
            unjudged: 1,
            notRun: 0,
            interrupted: 0,
            contended: 0,
            runnerFailure: 1
        );
        await AssertRunAsync(
            timings.GetProperty("run"),
            "unjudged",
            unjudged: 1,
            notRun: 0,
            interrupted: 0,
            contended: 0,
            runnerFailure: 1
        );
        await Assert.That(report.GetProperty("run").GetProperty("complete").GetBoolean()).IsFalse();
        await Assert
            .That(timings.GetProperty("counters").GetProperty("score").GetDouble())
            .IsEqualTo(0.5);
    }
}
