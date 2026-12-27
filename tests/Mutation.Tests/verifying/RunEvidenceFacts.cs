using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.RunEvidenceInputs;

namespace Mutation.Tests;

/// <summary>run の応答を要求したテストの識別子の観測で裏付ける判定の検査</summary>
public sealed class RunEvidenceFacts
{
    /// <summary>要求した全テストがちょうど一度ずつ完了し失敗が無い生存だけが Survived になること</summary>
    [Test]
    public async Task A_survival_with_every_requested_test_completed_once_is_survived()
    {
        var verdict = Judge(
            Completed(WorkerContract.OutcomeSurvived, failed: [], completed: ["a", "b"]),
            Expect()
        );

        await Assert.That(verdict).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>完了の欠落、重複、要求外、報告の欠如がある生存は 未判定になること</summary>
    /// <param name="completed">報告された完了の識別子の `,` 区切り。報告が無ければ不在</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("a")]
    [Arguments("a,a,b")]
    [Arguments("a,b,c")]
    [Arguments(null)]
    public async Task A_survival_without_exact_completion_is_unjudged(string? completed)
    {
        var verdict = Judge(
            Completed(WorkerContract.OutcomeSurvived, failed: [], completed?.Split(',')),
            Expect()
        );

        await Assert
            .That(verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })
            .IsTrue();
    }

    /// <summary>到達しなかった生存が 計画が許し 到達しなかったと観測したときだけ未被覆になること</summary>
    /// <param name="allowed">計画が到達しなかった生存を未被覆にしてよいとしたか</param>
    /// <param name="reached">新規 host で観測した到達。観測しない host では不在</param>
    /// <param name="noCoverage">未被覆になるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(true, false, true)]
    [Arguments(true, null, false)]
    [Arguments(true, true, false)]
    [Arguments(false, false, false)]
    public async Task Only_a_planned_and_observed_non_reach_becomes_no_coverage(
        bool allowed,
        bool? reached,
        bool noCoverage
    )
    {
        var response = Completed(
            WorkerContract.OutcomeSurvived,
            failed: [],
            completed: ["a", "b"]
        ) with
        {
            Reached = reached,
        };

        var verdict = Judge(response, Expect() with { NoCoverageIfUnreached = allowed });

        await Assert.That(verdict is MutantVerdict.NoCoverage).IsEqualTo(noCoverage);
        await Assert.That(verdict is MutantVerdict.Unjudged).IsEqualTo(reached is null);
    }

    /// <summary>probe 上限の超過、識別子の重なる要求、応答の無い process の終了は どれも未判定になること</summary>
    [Test]
    public async Task Probe_limits_ambiguous_requests_and_silent_exits_are_unjudged()
    {
        var hitLimit = Judge(
            Completed(WorkerContract.OutcomeHitLimit, failed: [], completed: ["a"]),
            Expect()
        );
        var ambiguous = Judge(
            Completed(WorkerContract.OutcomeSurvived, failed: [], completed: ["a"]),
            Expect() with
            {
                Requested = ["a", "a"],
            }
        );
        var silent = RunEvidence.Judge(new WorkerExchange(null), workerExited: true, Expect());

        await Assert
            .That(
                new[] { hitLimit, ambiguous, silent }.All(v =>
                    v is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure }
                )
            )
            .IsTrue();
    }

    /// <summary>worker が約束していない結末の値は、全テストの完了が揃っていても 値を示す未判定になること</summary>
    [Test]
    public async Task An_unknown_outcome_is_unjudged_and_named()
    {
        var verdict = Judge(Completed("surviveed", failed: [], completed: ["a", "b"]), Expect());

        await Assert
            .That(
                verdict
                    is MutantVerdict.Unjudged
                    {
                        Cause: UnjudgedCause.RunnerFailure { Detail: var detail }
                    }
                    && detail.Contains("surviveed", StringComparison.Ordinal)
            )
            .IsTrue();
    }

    /// <summary>期限か常駐メモリの上限を超えて止めた run は、crash でなく上限の超過になること</summary>
    [Test]
    public async Task An_expired_deadline_is_a_timeout()
    {
        var verdict = RunEvidence.Judge(
            new WorkerExchange(null, new Overrun.Deadline()),
            workerExited: false,
            Expect()
        );

        await Assert.That(verdict).IsEqualTo(new MutantVerdict.TimedOut());
        await Assert
            .That(
                RunEvidence.Judge(
                    new WorkerExchange(null, new Overrun.Memory(2L << 30)),
                    workerExited: true,
                    Expect()
                )
            )
            .IsEqualTo(new MutantVerdict.TimedOut(MemoryJudgement.Describe(2L << 30)));
    }

    /// <summary>対照の run が 要求した全テストをちょうど一度ずつ成功させたときだけ runner の失敗にならないこと</summary>
    [Test]
    public async Task A_control_counts_only_when_every_requested_test_passed_once()
    {
        string[] requested = ["a", "b"];

        var passed = RunEvidence.ControlFailure(
            Completed(WorkerContract.OutcomeSurvived, [], ["a", "b"]),
            requested
        );
        var failing = RunEvidence.ControlFailure(
            Completed(WorkerContract.OutcomeSurvived, ["a"], ["a", "b"]),
            requested
        );
        var killed = RunEvidence.ControlFailure(
            Completed(WorkerContract.OutcomeKilled, ["a"], ["a", "b"]),
            requested
        );
        var partial = RunEvidence.ControlFailure(
            Completed(WorkerContract.OutcomeSurvived, [], ["a"]),
            requested
        );

        await Assert.That(passed).IsNull();
        await Assert
            .That(new[] { failing, killed, partial }.All(failure => failure is not null))
            .IsTrue();
    }
}
