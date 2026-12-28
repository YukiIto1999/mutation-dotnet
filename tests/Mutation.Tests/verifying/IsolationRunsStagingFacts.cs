using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>次の変異の worker を、前の変異の実行の間に起動しておく段取りの検査</summary>
public sealed class IsolationRunsStagingFacts
{
    /// <summary>先に起動した worker が枠を占めていても、今の計画の別の worker を待たせ続けず、止めた計画も順番が来れば検査すること</summary>
    [Test]
    public async Task A_worker_started_ahead_gives_its_room_to_the_current_mutant()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, "W.A", 1, 1, true)
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
            )
        );
        using var isolations = new IsolationRuns(
            run.Launch,
            new TestRoster(["W.A"], [1]),
            detectionMatrix: false,
            RunDeadlines.Standard,
            lanes: 1,
            new MemoryAdmission(1000L, () => 1000L)
        );
        using var patience = new CancellationTokenSource(Patience.Limit);
        var ahead = Isolated(2);

        isolations.Prepare(ahead, patience.Token);
        var current = await isolations.RunAsync(Isolated(1), patience.Token);
        var later = await isolations.RunAsync(ahead, patience.Token);

        await Assert.That(current.Verdict).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(later.Verdict).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>次の計画を渡した実行は、その worker を今の計画の実行の間に開いておくこと</summary>
    [Test]
    public async Task The_worker_of_the_next_mutant_is_opened_during_the_current_run()
    {
        using var run = Surviving(1, 2);
        using var isolations = Isolations(run);
        using var patience = new CancellationTokenSource(Patience.Limit);

        await isolations.RunAsync(Isolated(1), patience.Token, next: Isolated(2));
        await isolations.DiscardStagedAsync();

        await Assert.That(await run.OpenedAsync()).IsEqualTo(2);
    }

    /// <summary>先に起動した worker が出番を待つ間の起動の求めは無視し、両方の計画を検査できること</summary>
    [Test]
    public async Task A_second_worker_is_not_started_ahead_of_the_waiting_one()
    {
        using var run = Surviving(1, 2);
        using var isolations = Isolations(run);
        using var patience = new CancellationTokenSource(Patience.Limit);

        isolations.Prepare(Isolated(1), patience.Token);
        isolations.Prepare(Isolated(2), patience.Token);
        var first = await isolations.RunAsync(Isolated(1), patience.Token);
        var second = await isolations.RunAsync(Isolated(2), patience.Token);

        await Assert.That(first.Verdict).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(second.Verdict).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(await run.OpenedAsync()).IsEqualTo(2);
    }

    /// <summary>取り消した後の求めでは先に起動せず、後の計画を取り消し済みの worker で走らせないこと</summary>
    [Test]
    public async Task No_worker_is_started_ahead_after_a_cancellation()
    {
        using var run = Surviving(1);
        using var isolations = Isolations(run);
        using var patience = new CancellationTokenSource(Patience.Limit);

        isolations.Prepare(Isolated(1), new CancellationToken(canceled: true));
        var outcome = await isolations.RunAsync(Isolated(1), patience.Token);

        await Assert.That(outcome.Verdict).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>先行起動した worker の初期化が中断しても process を残さず、後の計画は検査できること</summary>
    [Test]
    public async Task Discarding_a_failed_initialization_releases_its_worker_and_admission()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
            )
        );
        var timing = new FailedInitialization();
        using var isolations = new IsolationRuns(
            run.Launch with
            {
                Timing = timing,
            },
            new TestRoster(["W.A"], [1]),
            false,
            run.Deadlines,
            1,
            new MemoryAdmission(1000L, () => 1000L)
        );
        var plan = new MutantPlan(new MutantId(1), new MutantExecution.Isolated([new(0)], 30_000));

        isolations.Prepare(plan, CancellationToken.None);
        await isolations.DiscardStagedAsync();

        await Assert.That(ScriptedWorkerRun.IsRunning(timing.FailedWorker)).IsFalse();
        using var patience = new CancellationTokenSource(Patience.Limit);
        var next = await isolations.RunAsync(plan, patience.Token);
        await Assert.That(next.Verdict).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>挙げた変異が全て生き残る台本</summary>
    private static ScriptedWorkerRun Surviving(params int[] mutants) =>
        new([
            .. mutants.Select(mutant =>
                ScriptedWorkerRun.IsolatedAnswer(
                    mutant,
                    new WorkerResponse.RunCompleted(
                        WorkerContract.OutcomeSurvived,
                        null,
                        1,
                        1,
                        true
                    )
                )
            ),
        ]);

    /// <summary>一本の lane の、メモリで待たせない隔離実行</summary>
    private static IsolationRuns Isolations(ScriptedWorkerRun run) =>
        new(
            run.Launch,
            new TestRoster(["W.A"], [1]),
            detectionMatrix: false,
            run.Deadlines,
            lanes: 1,
            new MemoryAdmission(null)
        );

    /// <summary>一件だけのテストを新規 process で走らせる計画</summary>
    private static MutantPlan Isolated(int mutantId) =>
        new(new MutantId(mutantId), new MutantExecution.Isolated([new TestIndex(0)], 30_000));

    private sealed class FailedInitialization : WorkerTiming
    {
        public int FailedWorker { get; private set; }

        public override async Task<string?> WaitAsync(
            Task<string?> response,
            int processId,
            int sequence,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            var answer = await response.WaitAsync(cancellation);
            if (FailedWorker != 0)
                return answer;

            FailedWorker = processId;
            throw new InvalidOperationException("initialization interrupted");
        }
    }
}
