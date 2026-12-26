using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行が、一歩の失敗や取り消しで途中から外れたときの扱いの検査</summary>
public sealed class TestingOrchestratorWalkInterruptionFacts
{
    /// <summary>変異 1 を走らせた後の、W.A の不活性の対照の台本のキー</summary>
    private const string ControlAfterKill = "step:-1:W.A|after:1";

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

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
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
            ScriptedWorkerRun.IsolatedAnswer(1, new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true))
        );

        var execution = await run.ExecuteWalkAsync(Roster, Walk(0, 1, 2), 1, Certified(1, 0), Certified(3, 0), Certified(2, 1));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(3)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1]);
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        var failedIn = execution.Calls.Single(call => call is { Request: "step", MutantId: 1 }).Pid;
        await Assert.That(execution.Calls.Where(call => call is { Request: "step", MutantId: 3 or 2 }).All(call => call.Pid != failedIn)).IsTrue();
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }
}
