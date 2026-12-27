using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行が、一歩の失敗や取り消しで途中から外れたときの扱いの検査</summary>
public sealed class TestingOrchestratorWalkInterruptionFacts
{
    /// <summary>変異 1 を走らせた後の、W.A の不活性の対照の台本のキー</summary>
    private const string ControlAfterKill = "step:-1:W.A|after:1";

    /// <summary>順を裏付ける対照の無い証明付き計画は、検査の代わりに不足している前提を伝えること</summary>
    [Test]
    public async Task A_certified_plan_requires_a_serial_control()
    {
        using var run = new ScriptedWorkerRun(Steppable);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            run.ExecuteAsync(Roster, Certified(1, 0))
        );

        await Assert.That(error?.Message).Contains("直列の対照");
    }

    /// <summary>開設できない worker と期限を超えた一歩は理由を分けて報告し、新規 process の検査結果だけを採ること</summary>
    [Test]
    [Arguments(true, "could not open a worker")]
    [Arguments(false, "exceeded its time budget")]
    public async Task A_lost_walk_reports_why_it_needs_an_independent_verdict(
        bool refuse,
        string reason
    )
    {
        var delays = new Dictionary<string, int>();
        if (!refuse)
            delays.Add("step:1:W.A", ScriptedWorkerRun.NeverAnswers);
        using var run = ScriptedWorkerRun.WithScriptedTiming(
            delays,
            RunDeadlines.Standard,
            refuse
                ? ScriptedWorkerRun.InitAnswer(
                    ScriptedWorkerRun.SharedInitKey,
                    new WorkerResponse.Done()
                )
                : Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(1, new WorkerResponse.Failed("no host"))
        );

        var (execution, progress) = await run.ExecuteWalkReportingAsync(
            Roster,
            Walk(0, 1, 2),
            Certified(1, 0)
        );

        await Assert
            .That(progress.OfType<RunProgress.WalkIsolated>().Single().Reasons.Single().Reason)
            .Contains(reason);
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1]);
        await Assert.That(execution.Verdict(1)).IsTypeOf<MutantVerdict.Unjudged>();
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>順をたどれなくしたテストを、単位の先頭でなくても名前で伝えること</summary>
    [Test]
    public async Task A_stopped_walk_names_the_failing_member_of_the_unit()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                -1,
                "W.A,W.B",
                Stepped(WorkerContract.OutcomeKilled, reached: false, failed: "W.B")
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 3, 1, true)
            )
        );

        var (_, progress) = await run.ExecuteWalkReportingAsync(
            Roster,
            Units([0, 1], [2]),
            Certified(1, 2)
        );

        await Assert
            .That(progress.OfType<RunProgress.WalkIsolated>().Single().Reasons.Single().Reason)
            .Contains("the unmutated run of W.B failed");
    }

    /// <summary>新規 process に回した理由を、件数の多い順に、同数なら理由の順にまとめること</summary>
    [Test]
    public async Task Reasons_are_listed_from_the_most_common()
    {
        var survived = new WorkerResponse.RunCompleted(
            WorkerContract.OutcomeSurvived,
            null,
            3,
            1,
            true
        );
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(
                1,
                "W.A",
                Stepped(WorkerContract.OutcomeSurvived, changes: "Target:Registry.Items")
            ),
            Step(
                2,
                "W.A",
                Stepped(WorkerContract.OutcomeSurvived, changes: "Target:Registry.Items")
            ),
            Step(3, "W.B", Stepped(WorkerContract.OutcomeHitLimit)),
            Step(4, "W.B", Stepped(WorkerContract.OutcomeSurvived, reached: false)),
            ScriptedWorkerRun.IsolatedAnswer(1, survived),
            ScriptedWorkerRun.IsolatedAnswer(2, survived),
            ScriptedWorkerRun.IsolatedAnswer(3, survived),
            ScriptedWorkerRun.IsolatedAnswer(4, survived)
        );

        var (_, progress) = await run.ExecuteWalkReportingAsync(
            Roster,
            Walk(0, 1, 2),
            Certified(1, 0),
            Certified(2, 0),
            Certified(3, 1),
            Certified(4, 1)
        );

        await Assert
            .That(progress.OfType<RunProgress.WalkIsolated>().Single().Reasons)
            .IsEquivalentTo(
                [
                    ("the mutant left the process state changed", 2),
                    ("the covering unit did not reach the mutant", 1),
                    ("the probe budget was exhausted", 1),
                ],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    /// <summary>同じ位置の次の変異の一歩で取り消したら、確定を待つ生存も未判定のままにすること</summary>
    [Test]
    public async Task Cancellation_during_activation_does_not_confirm_a_pending_survivor()
    {
        using var run = new ScriptedWorkerRun(
            new Dictionary<string, int> { ["step:2:W.A"] = ScriptedWorkerRun.NeverAnswers },
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(2, "W.A", Stepped(WorkerContract.OutcomeSurvived))
        );

        var (execution, progress) = await run.ExecuteWalkCancellingAsync(
            Roster,
            Walk(0, 1, 2),
            calls => calls.Any(call => call is { Request: "step", MutantId: 2 }),
            Certified(1, 0),
            Certified(2, 0)
        );

        await Assert
            .That(execution.Verdict(1))
            .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
        await Assert
            .That(execution.Verdict(2))
            .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
        await Assert.That(progress.OfType<RunProgress.WalkIsolated>()).IsEmpty();
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>対照を待つ検出と、まだたどっていない位置の変異は、取り消すと結果を採らない未判定として残り、新規 process に回したとも報告しないこと</summary>
    /// <remarks>W.A で検出した変異 1 の対照の一歩が応えない間に取り消す。変異 2 の W.C にはたどり着かない</remarks>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task Cancelling_a_walk_leaves_held_and_unreached_mutants_not_run()
    {
        using var run = new ScriptedWorkerRun(
            new Dictionary<string, int> { [ControlAfterKill] = ScriptedWorkerRun.NeverAnswers },
            Steppable,
            Step(1, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            (ControlAfterKill, Stepped(WorkerContract.OutcomeSurvived))
        );

        var (execution, progress) = await run.ExecuteWalkCancellingAsync(
            Roster,
            Walk(0, 1, 2),
            calls => calls.Any(call => call is { Request: "step", Mode: "plain", MutantId: -1 }),
            Certified(1, 0),
            Certified(2, 2)
        );

        await Assert
            .That(execution.Verdict(1))
            .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
        await Assert
            .That(execution.Verdict(2))
            .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
        await Assert.That(progress.OfType<RunProgress.WalkIsolated>()).IsEmpty();
        await Assert.That(execution.IsolatedRuns()).IsEmpty();
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>活性化した一歩に応答が得られない変異は新規 process での検査に回し、同じ位置の残りと後の位置を作り直した worker で確定すること</summary>
    /// <remarks>変異 1 の一歩は台本になく失敗で返る。変異 3 は同じ W.A、変異 2 は W.B で確かめる</remarks>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_mutant_whose_step_fails_is_isolated_and_the_rest_are_walked_on_a_fresh_worker()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(3, "W.A", Stepped(WorkerContract.OutcomeKilled, failed: "W.A")),
            Step(2, "W.B", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)
            )
        );

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(1, 0),
            Certified(3, 0),
            Certified(2, 1)
        );

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        var failedIn = execution.Calls.Single(call => call is { Request: "step", MutantId: 1 }).Pid;
        await Assert
            .That(
                execution
                    .Calls.Where(call => call is { Request: "step", MutantId: 3 or 2 })
                    .All(call => call.Pid != failedIn)
            )
            .IsTrue();
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }
}
