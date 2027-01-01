using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行での状態の変化に応じた変異の扱いの検査</summary>
public sealed class TestingOrchestratorWalkStateFacts
{
    /// <summary>不活性の実行で状態を変える被覆テストの変異は事前状態を揃えられないので新規 process で検査すること</summary>
    [Test]
    public async Task A_covering_test_that_changes_state_sends_its_mutants_to_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                -1,
                "W.B",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    reached: false,
                    changes: "Target:Cache.Entries"
                )
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                3,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(3, 1));

        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([3]);
        await Assert.That(Steps(execution)).DoesNotContain("observe:3:W.B");
    }

    /// <summary>新規 process に回した理由に被覆テストが変えた状態の名前を先頭の三つまで挙げること</summary>
    [Test]
    public async Task The_reason_names_the_first_three_states_the_covering_test_changed()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                -1,
                "W.B",
                Stepped(WorkerContract.OutcomeSurvived, reached: false) with
                {
                    Changes = ["Target:A.X", "Target:B.X", "Target:C.X", "Target:D.X"],
                }
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                3,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)
            )
        );

        var (_, progress) = await run.ExecuteWalkReportingAsync(
            Roster,
            Walk(0, 1, 2),
            Certified(3, 1)
        );

        await Assert
            .That(progress.OfType<RunProgress.WalkIsolated>().Single().Reasons.Single().Reason)
            .IsEqualTo(
                "the covering test changed the process state: Target:A.X, Target:B.X, Target:C.X"
            );
    }

    /// <summary>
    /// 状態を変える被覆テストでは変異を走らせないこと
    /// 後の被覆テストが失敗すればその単位だけを対象にし失敗しなければ走らせていないテストを対象にして新規 process で先に試すこと
    /// </summary>
    [Test]
    public async Task A_covering_test_that_changes_state_makes_a_fresh_process_confirm_a_later_failure()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                -1,
                "W.B",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    reached: false,
                    changes: "Target:Cache.Entries"
                )
            ),
            Step(1, "W.C", Stepped(WorkerContract.OutcomeKilled, failed: "W.C")),
            Step(2, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.SubsetAnswer(
                1,
                "W.C",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.C", 1, 1, true)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                -1,
                "W.C",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                2,
                "W.B",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                -1,
                "W.B",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(1, 1, 2),
            TryingObserversFirst(2, 1, 2)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert
            .That(
                execution
                    .IsolatedRuns()
                    .Select(call => $"{call.MutantId}:{string.Join(",", call.TestIds)}")
                    .ToArray()
            )
            .IsEquivalentTo(["1:W.C", "-1:W.C", "2:W.B", "-1:W.B"]);
        await Assert.That(Steps(execution)).DoesNotContain("observe:1:W.B");
        await Assert.That(Steps(execution)).DoesNotContain("observe:2:W.B");
    }

    /// <summary>単位の結果が変異の判定を証明しない一歩ではその場で判定せず変異を新規 process で検査し後の変異は順をたどって判定すること</summary>
    /// <param name="outcome">一歩の結末</param>
    /// <param name="reached">単位が変異へ到達したか</param>
    /// <param name="failed">失敗したテスト(無ければ不在)</param>
    [Test]
    [Arguments(WorkerContract.OutcomeHitLimit, true, null)]
    [Arguments(WorkerContract.OutcomeSurvived, false, null)]
    [Arguments(WorkerContract.OutcomeKilled, true, "W.C")]
    [Arguments(WorkerContract.OutcomeKilled, true, null)]
    [Arguments("strange", true, null)]
    public async Task A_step_that_proves_nothing_sends_its_mutant_to_a_fresh_process(
        string outcome,
        bool reached,
        string? failed
    )
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(outcome, reached, failed)),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(1, 0),
            Certified(2, 1)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1]);
    }

    /// <summary>順をたどる間に変異の下で成功したテストを新規 process で先に試すテストから外すこと</summary>
    [Test]
    public async Task Tests_that_already_passed_under_the_mutant_are_not_tried_first()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(
                -1,
                "W.B",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    reached: false,
                    changes: "Target:Cache.Entries"
                )
            ),
            ScriptedWorkerRun.SubsetAnswer(
                1,
                "W.B",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.B", 1, 1, true)
            ),
            ScriptedWorkerRun.SubsetAnswer(
                -1,
                "W.B",
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, false)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            TryingObserversFirst(1, 0, 1)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert
            .That(
                execution
                    .IsolatedRuns()
                    .Select(call => string.Join(",", call.TestIds))
                    .Distinct()
                    .ToArray()
            )
            .IsEquivalentTo(["W.B"]);
    }
}
