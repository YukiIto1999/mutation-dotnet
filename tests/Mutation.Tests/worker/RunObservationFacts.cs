extern alias mutationWorker;
using mutationWorker::Mutation.Protocol;

using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>worker が一変異の run で観測した記録とそこから組む応答の検査</summary>
public sealed class RunObservationFacts
{
    /// <summary>最初の失敗が検出テストと probe 上限超過の有無を決め後続の失敗で変わらないこと</summary>
    [Test]
    public async Task First_failure_decides_the_killer_and_the_hit_limit()
    {
        var observation = new RunObservation(["id-b", "id-c"]);

        observation.Fail("id-b", "Calc.Sub", hitLimitExceeded: false);
        observation.Fail("id-c", "Calc.Mul", hitLimitExceeded: true);

        await Assert.That(observation.KillerTest).IsEqualTo("Calc.Sub");
        await Assert.That(observation.HitLimitExceeded).IsFalse();
    }

    /// <summary>失敗した全テストと結果まで観測した全テストが重複を除いて観測順に残ること</summary>
    [Test]
    public async Task Every_failed_and_completed_test_is_kept_once_in_observed_order()
    {
        var observation = new RunObservation(["id-a", "id-b", "id-c"]);

        observation.Pass("id-a");
        observation.Fail("id-c", "Calc.Mul", hitLimitExceeded: false);
        observation.Fail("id-b", "Calc.Sub", hitLimitExceeded: false);
        observation.Fail("id-b", "Calc.Sub", hitLimitExceeded: false);

        await Assert.That(string.Join(',', observation.FailedTestIds)).IsEqualTo("id-c,id-b");
        await Assert
            .That(string.Join(',', observation.CompletedTestIds))
            .IsEqualTo("id-a,id-c,id-b");
    }

    /// <summary>全テストの成功を観測した run だけが生存になり一意識別子の一覧も持つこと</summary>
    [Test]
    public async Task Run_where_every_requested_test_passed_survives()
    {
        var observation = new RunObservation(["id-a", "id-b"]);

        observation.Pass("id-a");
        observation.Pass("id-b");
        var response = RunOutcomes.Settle(observation, 1, reached: true);

        await Assert
            .That(
                response
                    is WorkerResponse.RunCompleted
                    {
                        Outcome: WorkerContract.OutcomeSurvived,
                        KillerTest: null
                    }
            )
            .IsTrue();
        var completed = (WorkerResponse.RunCompleted)response;
        await Assert.That(string.Join(',', completed.CompletedTestIds!)).IsEqualTo("id-a,id-b");
        await Assert.That(completed.FailedTestIds!).IsEmpty();
    }

    /// <summary>
    /// 検出した run が最初の失敗の一意識別子を失敗一覧の先頭に持つこと
    /// 全失敗を求めない run でも失敗一覧を持つこと
    /// </summary>
    [Test]
    public async Task Killed_run_names_the_killer_by_its_stable_id()
    {
        var observation = new RunObservation(["id-a", "id-b"]);

        observation.Pass("id-a");
        observation.Fail("id-b", "Calc.Sub(2)", hitLimitExceeded: false);
        var response = RunOutcomes.Settle(observation, 1, reached: true);

        await Assert
            .That(
                response
                    is WorkerResponse.RunCompleted
                    {
                        Outcome: WorkerContract.OutcomeKilled,
                        KillerTest: "Calc.Sub(2)"
                    }
            )
            .IsTrue();
        await Assert
            .That(((WorkerResponse.RunCompleted)response).FailedTestIds![0])
            .IsEqualTo("id-b");
    }

    /// <summary>assertion の失敗と runner の障害が同時に届いたときは帰属を証明できないため検出にしないこと</summary>
    [Test]
    public async Task Runner_fault_invalidates_an_otherwise_witnessed_failure()
    {
        var observation = new RunObservation(["id-a"]);
        observation.Fail("id-a", "Calc.Add", hitLimitExceeded: false);
        observation.Fault("adapter aborted");

        var response = RunOutcomes.Settle(observation, 1, reached: true);
        await Assert
            .That(
                response is WorkerResponse.Failed { Error: var reason }
                    && reason.Contains("adapter aborted", StringComparison.Ordinal)
            )
            .IsTrue();
    }

    /// <summary>結果のないテストが残る run は生存でなく失敗の応答になること</summary>
    [Test]
    public async Task Run_with_a_missing_result_is_not_a_survival()
    {
        var observation = new RunObservation(["id-a", "id-b"]);

        observation.Pass("id-a");
        observation.Start("id-b");
        var response = RunOutcomes.Settle(observation, 1, reached: true);

        await Assert
            .That(
                response is WorkerResponse.Failed { Error: var error }
                    && error.Contains("id-b", StringComparison.Ordinal)
            )
            .IsTrue();
    }

    /// <summary>skip されたテストが残る run は生存でなく失敗の応答になること</summary>
    [Test]
    public async Task Run_with_a_skipped_test_is_not_a_survival()
    {
        var observation = new RunObservation(["id-a", "id-b"]);

        observation.Pass("id-a");
        observation.Skip("id-b");

        await Assert
            .That(RunOutcomes.Settle(observation, 1, reached: true) is WorkerResponse.Failed)
            .IsTrue();
    }

    /// <summary>成功しても skip も観測したテスト(データ行の一部の skip)は成功に数えないこと</summary>
    [Test]
    public async Task Partly_skipped_test_is_not_a_survival()
    {
        var observation = new RunObservation(["id-a"]);

        observation.Pass("id-a");
        observation.Skip("id-a");

        await Assert
            .That(RunOutcomes.Settle(observation, 1, reached: true) is WorkerResponse.Failed)
            .IsTrue();
    }

    /// <summary>テスト結果の外の異常を観測した失敗のない run は生存でなく失敗の応答になること</summary>
    [Test]
    public async Task Fault_outside_test_results_is_not_a_survival()
    {
        var observation = new RunObservation(["id-a"]);

        observation.Pass("id-a");
        observation.Fault("ITestClassCleanupFailure: System.Exception: boom");

        await Assert
            .That(RunOutcomes.Settle(observation, 1, reached: true) is WorkerResponse.Failed)
            .IsTrue();
    }

    /// <summary>要求外のテストの失敗は検出に数えず異常として生存も妨げること</summary>
    [Test]
    public async Task Failure_of_an_unrequested_test_is_neither_a_kill_nor_a_survival()
    {
        var observation = new RunObservation(["id-a"]);

        observation.Pass("id-a");
        observation.Fail("id-x", "Other.Test", hitLimitExceeded: false);

        await Assert.That(observation.KillerTest).IsNull();
        await Assert
            .That(RunOutcomes.Settle(observation, 1, reached: true) is WorkerResponse.Failed)
            .IsTrue();
    }

    /// <summary>失敗の観測があれば他のテストの結果が欠けても検出になること</summary>
    [Test]
    public async Task Failure_settles_a_kill_even_when_other_results_are_missing()
    {
        var observation = new RunObservation(["id-a", "id-b"]);

        observation.Fail("id-a", "Calc.Add", hitLimitExceeded: false);
        var response = RunOutcomes.Settle(observation, 1, reached: true);

        await Assert
            .That(response is WorkerResponse.RunCompleted { Outcome: WorkerContract.OutcomeKilled })
            .IsTrue();
        await Assert
            .That(string.Join(',', ((WorkerResponse.RunCompleted)response).CompletedTestIds!))
            .IsEqualTo("id-a");
    }

    /// <summary>probe 上限超過による最初の失敗が hitlimit になること</summary>
    [Test]
    public async Task Hit_limit_failure_settles_as_hit_limit()
    {
        var observation = new RunObservation(["id-a"]);

        observation.Fail("id-a", "Calc.Loop", hitLimitExceeded: true);

        await Assert
            .That(
                RunOutcomes.Settle(observation, 1, reached: true)
                    is WorkerResponse.RunCompleted { Outcome: WorkerContract.OutcomeHitLimit }
            )
            .IsTrue();
    }
}
