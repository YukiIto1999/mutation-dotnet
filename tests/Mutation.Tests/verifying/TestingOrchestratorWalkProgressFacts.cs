using Mutation.Domain;
using Mutation.Protocol;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行が伝える進みと変異ごとに数える走らせたテストの数の検査</summary>
public sealed class TestingOrchestratorWalkProgressFacts
{
    /// <summary>
    /// 変異の通らない位置でも同じ位置の変異の間でも進みを伝えること
    /// 終了時には全ての仕事を終えたと伝えること
    /// </summary>
    [Test]
    public async Task Every_position_and_the_end_of_the_walk_advance_the_reported_progress()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(1, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.A", Stepped(WorkerContract.OutcomeSurvived))
        );

        var (_, progress) = await run.ExecuteWalkReportingAsync(
            Roster,
            Walk(0, 1, 2),
            Certified(1, 0, 2),
            Certified(2, 0)
        );

        // 仕事は不活性の実行と変異の実行で位置 0 が 3・位置 1 が 1・位置 2 が 2 の計 6
        await Assert
            .That(progress.OfType<RunProgress.WalkAdvanced>().Select(advanced => advanced.Percent))
            .IsEquivalentTo(
                [16, 33, 50, 66, 83, 100],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    /// <summary>始まりの進みに証明付きと共有の変異を合わせた数・新規 process の変異の数・並列数を伝えること</summary>
    [Test]
    public async Task The_start_reports_how_many_mutants_share_a_worker_and_how_many_need_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.SharedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
            ),
            ScriptedWorkerRun.SharedAnswer(
                3,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                4,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
            )
        );
        TestIndex[] order = [new(0)];

        var (_, progress) = await run.ExecuteWalkReportingAsync(
            Roster,
            Walk(0, 1, 2),
            Certified(1, 0),
            new MutantPlan(new MutantId(2), new MutantExecution.Resident(order, 30_000)),
            new MutantPlan(new MutantId(3), new MutantExecution.Resident(order, 30_000)),
            new MutantPlan(new MutantId(4), new MutantExecution.Isolated(order, 30_000))
        );

        await Assert
            .That(progress.OfType<RunProgress.ExecutionStarted>().Single())
            .IsEqualTo(new RunProgress.ExecutionStarted(3, 1, 1));
    }

    /// <summary>共有実行で決まった変異の記録を検出でも生存でも新規 process の実行と区別すること</summary>
    [Test]
    public async Task Mutants_decided_by_the_walk_are_not_recorded_as_fresh_process_runs()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            Step(2, "W.A", Stepped(WorkerContract.OutcomeSurvived))
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(1, 0),
            Certified(2, 0)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert
            .That(execution.Result.Timings.Select(timing => timing.Isolated))
            .IsEquivalentTo([false, false]);
    }

    /// <summary>走らせたテストの数に単位を途中で打ち切れば始めたテストだけを数え新規 process に回した変異では共有実行の分も足すこと</summary>
    [Test]
    public async Task Executed_tests_count_what_started_and_include_the_walk_before_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(1, "W.A,W.B", Stepped(WorkerContract.OutcomeKilled, failed: "W.A", executed: 1)),
            Step(
                2,
                "W.A,W.B",
                Stepped(
                    WorkerContract.OutcomeSurvived,
                    changes: "Target:Registry.Items",
                    executed: 2
                )
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Units([0, 1], [2]),
            1,
            Certified(1, 0, 1),
            Certified(2, 0, 1)
        );

        var executed = execution.Result.Timings.ToDictionary(
            timing => timing.MutantId.Value,
            timing => timing.ExecutedTests
        );
        await Assert.That(executed[1]).IsEqualTo(1);
        await Assert.That(executed[2]).IsEqualTo(5);
    }
}
