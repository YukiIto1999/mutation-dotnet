using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>数えたテストと所要時間と実行形を変異ごとの実行の記録が何から取るかの検査</summary>
/// <remarks>台本の worker が返す実行数と応答の前の待ちで記録の値が決まる状況の作成</remarks>
public sealed class TestingOrchestratorTimingFacts
{
    /// <summary>名簿の先頭のテスト名</summary>
    private const string AddTest = "Calc.Add";

    /// <summary>名簿の二番目のテスト名</summary>
    private const string SubTest = "Calc.Sub";

    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    private const double BudgetMs = 30_000;

    /// <summary>台本の時計での隔離側の所要時間</summary>
    private const int IsolatedElapsedMs = 300;

    /// <summary>二件のテストの名簿</summary>
    private static readonly TestRoster Roster = new([AddTest, SubTest], [10, 10]);

    /// <summary>共有の実行の記録が worker の数えた実行数を使い数えられない worker では計画したテスト数を使うこと</summary>
    /// <remarks>
    /// どちらの変異も計画したテストは二件
    /// 一件目の変異は一件で打ち切り
    /// 二件目の変異の応答は実行数を持たない応答
    /// </remarks>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_shared_run_counts_the_tests_the_worker_started_or_the_planned_tests_when_it_cannot_count()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.SharedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, AddTest, 1, 1, true)
            ),
            ScriptedWorkerRun.SharedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, null, 1, true)
            )
        );

        var execution = await run.ExecuteAsync(Roster, Resident(1, 0, 1), Resident(2, 0, 1));

        await Assert
            .That(ExecutedTests(execution))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    /// <summary>隔離の実行の記録が worker の数えた実行数を使い数えられない worker では計画したテスト数を使うこと</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task An_isolated_run_counts_the_tests_the_worker_started_or_the_planned_tests_when_it_cannot_count()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, AddTest, 1, 1, true)
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, null, 1, true)
            )
        );

        var execution = await run.ExecuteAsync(Roster, Isolated(1, 0, 1), Isolated(2, 0, 1));

        await Assert
            .That(ExecutedTests(execution))
            .IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    /// <summary>最初の失敗で打ち切った隔離の実行では終わりを観測していないテストも始めていれば実行数に数えること</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task An_isolated_run_counts_a_started_test_that_did_not_finish()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(
                    WorkerContract.OutcomeKilled,
                    AddTest,
                    2,
                    1,
                    Reached: true,
                    FailedTestIds: [AddTest],
                    CompletedTestIds: [AddTest]
                )
            )
        );

        var execution = await run.ExecuteAsync(Roster, Isolated(1, 0, 1));

        await Assert.That(ExecutedTests(execution).Single()).IsEqualTo(2);
    }

    /// <summary>隔離して全失敗を調べた変異の時間に実際のテスト応答の待ちを含むこと</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task Isolated_matrix_time_includes_the_run_to_completion()
    {
        using var run = ScriptedWorkerRun.WithScriptedTiming(
            new Dictionary<string, int> { [ScriptedWorkerRun.IsolatedKey(1)] = IsolatedElapsedMs },
            RunDeadlines.Standard,
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                Recorded(failed: [SubTest], completed: [AddTest, SubTest])
            )
        );

        var execution = await run.ExecuteDetectionMatrixAsync(Roster, Isolated(1, 0, 1));

        await Assert.That(execution.Result.Timings.Single().ElapsedMs).IsEqualTo(IsolatedElapsedMs);
    }

    /// <summary>失敗を応えた共有の実行が確定せずに新規 process で確かめ直されてその実行が記録されること</summary>
    /// <remarks>
    /// 活性化の下で data source の列挙が変わり共有 worker が要求したテストの結果を返せなかった状況
    /// 隔離側では変異の下で名簿を再発見
    /// </remarks>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_shared_run_answered_with_a_failure_is_judged_again_in_a_fresh_process()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.SharedAnswer(
                1,
                new WorkerResponse.Failed("要求したテストの結果がない")
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(
                    WorkerContract.OutcomeKilled,
                    SubTest,
                    2,
                    1,
                    Reached: true,
                    FailedTestIds: [SubTest],
                    CompletedTestIds: [AddTest, SubTest]
                )
            )
        );

        var execution = await run.ExecuteAsync(Roster, Resident(1, 0, 1));

        await Assert
            .That(execution.Result.Timings.Single() is { ExecutedTests: 2, Isolated: true })
            .IsTrue();
        await Assert.That(execution.Result.WorkerRestarts).IsEqualTo(1);
        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed(SubTest));
    }

    /// <summary>変異ごとの実行の記録の実行数を変異の連番順に並べた列</summary>
    private static int[] ExecutedTests(ScriptedExecution execution) =>
        execution
            .Result.Timings.OrderBy(timing => timing.MutantId.Value)
            .Select(timing => timing.ExecutedTests)
            .ToArray();

    /// <summary>共有 worker で実行する計画の組み立て</summary>
    private static MutantPlan Resident(int mutantId, params int[] tests) =>
        new(new MutantId(mutantId), new MutantExecution.Resident(Order(tests), BudgetMs));

    /// <summary>隔離 process で実行する計画の組み立て</summary>
    private static MutantPlan Isolated(int mutantId, params int[] tests) =>
        new(new MutantId(mutantId), new MutantExecution.Isolated(Order(tests), BudgetMs));

    /// <summary>名簿の連番からのテスト列の組み立て</summary>
    private static TestIndex[] Order(params int[] tests) =>
        tests.Select(test => new TestIndex(test)).ToArray();

    /// <summary>全失敗を記録した到達済みの run 応答の組み立て</summary>
    private static WorkerResponse.RunCompleted Recorded(string[] failed, string[] completed) =>
        new(
            failed.Length > 0 ? WorkerContract.OutcomeKilled : WorkerContract.OutcomeSurvived,
            failed.FirstOrDefault(),
            completed.Length,
            1,
            true,
            failed,
            completed
        );
}
