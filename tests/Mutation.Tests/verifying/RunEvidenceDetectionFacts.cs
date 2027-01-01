using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.RunEvidenceInputs;

namespace Mutation.Tests;

/// <summary>完了したテストの失敗の識別子を使って検出の応答を変異に帰属させる判定の検査</summary>
public sealed class RunEvidenceDetectionFacts
{
    /// <summary>最初の失敗で打ち切った検出については完了したテストの失敗を識別子で示せばその識別子の Killed になること</summary>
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

    /// <summary>完了していないテストの失敗を含む検出か失敗が重なる検出か全失敗の記録で完了が欠けた検出は未判定になること</summary>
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

    /// <summary>失敗したテストを一件も示さない検出は未判定になること</summary>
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

    /// <summary>活性の変異へ到達しなかったと観測した run の失敗は変異に帰属できないので未判定になること</summary>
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
}
