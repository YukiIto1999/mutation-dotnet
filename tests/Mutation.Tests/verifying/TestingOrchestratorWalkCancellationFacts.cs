using Mutation.Domain;
using Mutation.Protocol;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行を途中で取り消したときに確定を待つ変異とたどっていない変異を未実行に残すことの検査</summary>
public sealed class TestingOrchestratorWalkCancellationFacts
{
    /// <summary>変異 1 を走らせた後に W.A の不活性の対照を行う台本のキー</summary>
    private const string ControlAfterKill = "step:-1:W.A|after:1";

    /// <summary>同じ位置の次の変異の一歩で取り消したら確定を待つ生存も未判定のままにすること</summary>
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

    /// <summary>対照を待つ検出とまだたどっていない位置の変異は取り消すと結果を採らない未判定として残り新規 process に回したとも報告しないこと</summary>
    /// <remarks>
    /// W.A で検出した変異 1 の対照の一歩が応えない間の取り消し
    /// 変異 2 の W.C には未到達
    /// </remarks>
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
}
