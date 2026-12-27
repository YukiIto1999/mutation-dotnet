using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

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

    /// <summary>最初の失敗で打ち切った検出が 完了したテストの失敗を識別子で示せば その識別子の Killed になること</summary>
    [Test]
    public async Task An_early_stopped_detection_names_the_failed_test_by_its_identifier()
    {
        var response = Completed(WorkerContract.OutcomeKilled, failed: ["a"], completed: ["a"]) with
        {
            KillerTest = "Display name",
        };

        var verdict = Judge(response, Expect());

        await Assert.That(verdict).IsEqualTo(new MutantVerdict.Killed("a"));
    }

    /// <summary>完了していないテストの失敗か 重なる失敗か 全失敗の記録で完了が欠けた検出は 未判定になること</summary>
    /// <param name="failed">報告された失敗の識別子</param>
    /// <param name="completed">報告された完了の識別子</param>
    /// <param name="allFailures">全失敗の記録を求めた run か</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(new[] { "b" }, new[] { "a" }, false)]
    [Arguments(new[] { "a", "a" }, new[] { "a" }, false)]
    [Arguments(new[] { "a" }, new[] { "a" }, true)]
    public async Task A_detection_without_attributable_evidence_is_unjudged(
        string[] failed,
        string[] completed,
        bool allFailures
    )
    {
        var verdict = Judge(
            Completed(WorkerContract.OutcomeKilled, failed, completed),
            Expect() with
            {
                AllFailures = allFailures,
            }
        );

        await Assert
            .That(verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })
            .IsTrue();
    }

    /// <summary>失敗したテストを一件も示さない検出は 未判定になること</summary>
    [Test]
    public async Task A_detection_naming_no_failed_test_is_unjudged()
    {
        var verdict = Judge(
            Completed(WorkerContract.OutcomeKilled, failed: [], completed: ["a"]),
            Expect()
        );

        await Assert
            .That(verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })
            .IsTrue();
    }

    /// <summary>活性の変異へ到達しなかったと観測した run の失敗は 変異に帰属できないので未判定になること</summary>
    [Test]
    public async Task A_failure_while_the_mutant_was_never_reached_is_unjudged()
    {
        var response = Completed(WorkerContract.OutcomeKilled, failed: ["a"], completed: ["a"]) with
        {
            Reached = false,
        };

        var verdict = Judge(response, Expect());

        await Assert
            .That(verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })
            .IsTrue();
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

    /// <summary>変異で名簿が空になれば、失敗がなくても生存の証拠にならないこと</summary>
    [Test]
    public async Task A_mutant_that_empties_the_roster_has_no_witness_for_survival()
    {
        var completed = Completed(WorkerContract.OutcomeSurvived, [], []) with
        {
            MutatedRoster = [],
        };

        var verdict = Judge(completed, Expect());

        var detail = verdict
            is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure failure }
            ? failure.Detail
            : "";
        await Assert.That(detail).Contains("no test was requested");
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

    /// <summary>変異の下で名簿が変わった run は 変異後の名簿の観測で判定し、名簿の変化そのものを検出に数えないこと</summary>
    /// <remarks>data source の列挙を通る変異が b を b' に変えた run。無変異の名簿で完了を求めると、生存も検出も未判定になっていた</remarks>
    /// <param name="failed">変異後の名簿で失敗したテストの `,` 区切り。無ければ空</param>
    /// <param name="completed">変異後の名簿で完了したテストの `,` 区切り</param>
    /// <param name="expected">判定の記述。Killed:{検出テスト}、Survived、Unjudged のどれか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("", "a,b'", "Survived")]
    [Arguments("b'", "a,b'", "Killed:b")]
    [Arguments("a", "a,b'", "Killed:a")]
    [Arguments("", "a", "Unjudged")]
    public async Task A_run_whose_roster_the_mutant_changed_is_judged_on_the_mutated_roster(
        string failed,
        string completed,
        string expected
    )
    {
        string[] failures = failed.Length == 0 ? [] : failed.Split(',');
        var outcome =
            failures.Length > 0 ? WorkerContract.OutcomeKilled : WorkerContract.OutcomeSurvived;
        var response = Completed(outcome, failures, completed.Split(',')) with
        {
            MutatedRoster = ["a", "b'"],
        };

        var verdict = Judge(response, Expect());

        await Assert.That(Describe(verdict)).IsEqualTo(expected);
    }

    /// <summary>変異が幾つものテストを別の識別子に変えた検出は 要求した順で最初に消えたテストで記すこと</summary>
    [Test]
    public async Task A_failure_after_several_tests_vanished_names_the_first_requested_one()
    {
        var response = Completed(WorkerContract.OutcomeKilled, ["b'"], ["a'", "b'"]) with
        {
            MutatedRoster = ["a'", "b'"],
        };

        var verdict = Judge(response, Expect());

        await Assert.That(verdict).IsEqualTo(new MutantVerdict.Killed("a"));
    }

    /// <summary>テストが増えただけの名簿で 増えたテストが失敗した検出は 要求した名簿に無いそのテストの識別子と表示名で記すこと</summary>
    [Test]
    public async Task A_failure_of_a_test_the_mutant_added_names_that_test()
    {
        var response = Completed(WorkerContract.OutcomeKilled, ["c"], ["a", "b", "c"]) with
        {
            MutatedRoster = ["a", "b", "c"],
            KillerTest = "Calc.Added",
        };

        var verdict = Judge(response, Expect() with { AllFailures = true });

        await Assert
            .That(verdict)
            .IsEqualTo(new MutantVerdict.Killed("c") { KillerName = "Calc.Added" });
    }

    /// <summary>二件を要求した、最初の失敗で打ち切る run の条件</summary>
    private static RunExpectation Expect() =>
        new(["a", "b"], AllFailures: false, NoCoverageIfUnreached: false);

    /// <summary>結末と識別子の列を持つ run の応答</summary>
    private static WorkerResponse.RunCompleted Completed(
        string outcome,
        IReadOnlyList<string> failed,
        string[]? completed
    ) =>
        new(
            outcome,
            null,
            completed?.Length,
            1,
            Reached: true,
            FailedTestIds: failed,
            CompletedTestIds: completed
        );

    /// <summary>応答を得て worker が生きている run の判定</summary>
    private static MutantVerdict Judge(
        WorkerResponse.RunCompleted response,
        RunExpectation expectation
    ) => RunEvidence.Judge(new WorkerExchange(response), workerExited: false, expectation);

    /// <summary>判定の比較用の記述</summary>
    private static string Describe(MutantVerdict verdict) =>
        verdict switch
        {
            MutantVerdict.Killed killed => $"Killed:{killed.KillerTest}",
            MutantVerdict.Survived => "Survived",
            MutantVerdict.Unjudged => "Unjudged",
            _ => verdict.ToString(),
        };
}
