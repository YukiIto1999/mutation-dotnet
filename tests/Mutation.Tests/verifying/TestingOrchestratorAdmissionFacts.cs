using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>worker 一つ分のメモリしか無い機で、どの実行形の worker も重ねずに全ての変異を確定することの検査</summary>
[NotInParallel]
public sealed class TestingOrchestratorAdmissionFacts
{
    /// <summary>台本の worker 一つ分の必要量</summary>
    private const long PeakBytes = 100;

    /// <summary>worker 一つには足り、二つには足りない空き</summary>
    private const long RoomForOne = 150;

    /// <summary>先の worker が走る間に、待たされない worker なら起動し終える長さ</summary>
    private const int LongRunMs = 1_000;

    /// <summary>二つの lane があっても共有 worker を一つだけ起動し、その worker が全ての計画を確定すること</summary>
    [Test]
    public async Task Shared_lanes_do_not_start_a_worker_that_memory_cannot_hold()
    {
        using var run = new ScriptedWorkerRun(
            new Dictionary<string, int> { [ScriptedWorkerRun.SharedKey(1)] = LongRunMs },
            ScriptedWorkerRun.SharedAnswer(1, Survived()),
            ScriptedWorkerRun.SharedAnswer(2, Survived()),
            ScriptedWorkerRun.SharedAnswer(3, Survived())
        )
        {
            HostPeakBytes = PeakBytes,
            FreeBytes = RoomForOne,
        };

        var execution = await run.ExecuteLanesAsync(
            Roster,
            2,
            Resident(1),
            Resident(2),
            Resident(3)
        );

        await Assert
            .That(
                execution.Result.Verdicts.Values.All(verdict => verdict is MutantVerdict.Survived)
            )
            .IsTrue();
        await Assert.That(execution.Calls.Select(call => call.Pid).Distinct().Count()).IsEqualTo(1);
    }

    /// <summary>上限を超えた共有実行の確かめが、共有 worker の返した枠で始まり、待ち続けないこと</summary>
    [Test]
    public async Task An_exceeded_shared_run_returns_its_room_to_its_own_adjudication()
    {
        using var run = ScriptedWorkerRun.WithScriptedTiming(
            new Dictionary<string, int>
            {
                [ScriptedWorkerRun.SharedKey(1)] = ScriptedWorkerRun.NeverAnswers,
                [ScriptedWorkerRun.IsolatedKey(1)] = ScriptedWorkerRun.NeverAnswers,
            },
            new RunDeadlines(TimeSpan.Zero),
            ScriptedWorkerRun.IsolatedAnswer(-1, Survived()),
            ScriptedWorkerRun.SharedAnswer(2, Survived())
        );
        run.HostPeakBytes = PeakBytes;
        run.FreeBytes = RoomForOne;

        var execution = await run.ExecuteAsync(Roster, Resident(1), Resident(2))
            .WaitAsync(Patience.Limit);

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.TimedOut());
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>先に起動した隔離の worker が枠を占めていても、共有 worker が待ち続けず、どちらの変異も確定すること</summary>
    [Test]
    public async Task A_shared_run_takes_the_room_of_an_isolated_worker_started_ahead()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.SharedAnswer(1, Survived()),
            ScriptedWorkerRun.IsolatedAnswer(2, Survived())
        )
        {
            HostPeakBytes = PeakBytes,
            FreeBytes = RoomForOne,
        };

        var execution = await run.ExecuteLanesAsync(
                Roster,
                1,
                Resident(1),
                new MutantPlan(new(2), new MutantExecution.Isolated([new(0)], 30_000))
            )
            .WaitAsync(Patience.Limit);

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>順をたどる worker を二つ望んでも一つだけ起動し、その worker が全ての変異を確定すること</summary>
    [Test]
    public async Task Walkers_are_no_more_than_memory_can_hold()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(7, "W.A", Stepped(WorkerContract.OutcomeSurvived)),
            Step(8, "W.C", Stepped(WorkerContract.OutcomeSurvived))
        )
        {
            HostPeakBytes = PeakBytes,
            FreeBytes = RoomForOne,
        };

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            2,
            Certified(7, 0),
            Certified(8, 2)
        );

        await Assert.That(execution.Verdict(7)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Verdict(8)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.Calls.Select(call => call.Pid).Distinct().Count()).IsEqualTo(1);
    }

    /// <summary>順をたどる worker の間は、次の隔離の worker を先に起動しないこと</summary>
    [Test]
    public async Task The_next_isolated_worker_is_not_started_beside_a_walker_without_room()
    {
        using var run = new ScriptedWorkerRun(
            Steppable,
            Step(7, "W.C", Stepped(WorkerContract.OutcomeSurvived)),
            ScriptedWorkerRun.IsolatedAnswer(1, Survived())
        )
        {
            HostPeakBytes = PeakBytes,
            FreeBytes = RoomForOne,
        };

        var execution = await run.ExecuteWalkAsync(
            Roster,
            Walk(0, 1, 2),
            1,
            Certified(7, 2),
            new MutantPlan(new(1), new MutantExecution.Isolated([new(0)], 30_000))
        );

        var walker = execution.Calls.First(call => call.Request == "step").Pid;
        var calls = execution.Calls.ToList();
        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert
            .That(calls.FindIndex(call => call.Pid != walker))
            .IsGreaterThan(calls.FindLastIndex(call => call.Request == "step"));
    }

    /// <summary>先頭のテストだけを共有 worker で走らせる計画</summary>
    private static MutantPlan Resident(int mutantId) =>
        new(new MutantId(mutantId), new MutantExecution.Resident([new TestIndex(0)], 300));

    /// <summary>一件のテストが成功した応答</summary>
    private static WorkerResponse.RunCompleted Survived() =>
        new(WorkerContract.OutcomeSurvived, null, 1, 1, true);
}
