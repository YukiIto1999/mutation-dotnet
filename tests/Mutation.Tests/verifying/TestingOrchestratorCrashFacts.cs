using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>run の応答を返さず終了した worker を、変異による検出と環境の失敗に分ける境界の検査</summary>
/// <remarks>
/// 台本の worker は、要求したテストが台本の識別子を全て含むとき、応答を書かずに process を終える。無限再帰の変異が test host ごと落とす stack overflow の再現
/// </remarks>
[NotInParallel]
public sealed class TestingOrchestratorCrashFacts
{
    /// <summary>変異のない対照の run を指す連番</summary>
    private const int ControlId = -1;

    /// <summary>変異一件の実行時間予算。台本の worker は待たずに応えるので、期限には届かない</summary>
    private const double BudgetMs = 30_000;

    /// <summary>落ちる原因を置く三番目のテスト</summary>
    private const string CrashingTest = "Calc.C";

    /// <summary>四件のテストの名簿</summary>
    private static readonly TestRoster Roster = new(
        ["Calc.A", "Calc.B", CrashingTest, "Calc.D"],
        [10, 10, 10, 10]
    );

    /// <summary>共有 worker と隔離 process の両方を落とすテストへ、テスト列を半分ずつ絞り、そのテストの検出にすること</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_crash_is_narrowed_to_the_test_that_brings_the_worker_down()
    {
        using var run = Crashing(
            new Dictionary<string, string[]>
            {
                [ScriptedWorkerRun.SharedKey(1)] = [CrashingTest],
                [ScriptedWorkerRun.IsolatedKey(1)] = [CrashingTest],
            }
        );

        var execution = await run.ExecuteAsync(Roster, Resident(1, 0, 1, 2, 3));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed(CrashingTest));
        await Assert
            .That(string.Join(' ', Requested(execution)))
            .IsEqualTo(
                "1:Calc.A,Calc.B,Calc.C,Calc.D -1:Calc.A,Calc.B,Calc.C,Calc.D 1:Calc.A,Calc.B 1:Calc.C,Calc.D 1:Calc.C"
            );
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>二つのテストが揃ったときだけ落ちるなら、一件に帰せないので検出に数えず runner の失敗の未判定にすること</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_crash_that_needs_tests_from_both_halves_is_unjudged()
    {
        using var run = Crashing(
            new Dictionary<string, string[]>
            {
                [ScriptedWorkerRun.SharedKey(1)] = [],
                [ScriptedWorkerRun.IsolatedKey(1)] = ["Calc.A", "Calc.D"],
            }
        );

        var execution = await run.ExecuteAsync(Roster, Resident(1, 0, 1, 2, 3));

        await Assert
            .That(
                execution.Verdict(1)
                    is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure }
            )
            .IsTrue();
        await Assert
            .That(string.Join(' ', Requested(execution)))
            .IsEqualTo(
                "1:Calc.A,Calc.B,Calc.C,Calc.D -1:Calc.A,Calc.B,Calc.C,Calc.D 1:Calc.A,Calc.B 1:Calc.C,Calc.D"
            );
    }

    /// <summary>変異のない対照の実行も落ちるなら、環境の失敗として、部分の実行をせず runner の失敗の未判定にすること</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_crash_while_the_control_run_also_crashes_is_unjudged_without_narrowing()
    {
        using var run = Crashing(
            new Dictionary<string, string[]>
            {
                [ScriptedWorkerRun.SharedKey(1)] = [],
                [ScriptedWorkerRun.IsolatedKey(1)] = [],
                [ScriptedWorkerRun.IsolatedKey(ControlId)] = [],
            }
        );

        var execution = await run.ExecuteAsync(Roster, Resident(1, 0, 1, 2, 3));

        await Assert
            .That(
                execution.Verdict(1)
                    is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure }
            )
            .IsTrue();
        await Assert.That(string.Join(',', execution.IsolatedMutants())).IsEqualTo("1,-1");
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>一件だけのテスト列で落ちた変異は、もう一度走らせて落ちることを確かめてから、そのテストの検出にすること</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_crash_with_a_single_test_is_a_detection_once_it_reproduces()
    {
        using var run = Crashing(
            new Dictionary<string, string[]>
            {
                [ScriptedWorkerRun.SharedKey(1)] = [],
                [ScriptedWorkerRun.IsolatedKey(1)] = [],
            }
        );

        var execution = await run.ExecuteAsync(Roster, Resident(1, 2));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed(CrashingTest));
        await Assert.That(string.Join(',', execution.IsolatedMutants())).IsEqualTo("1,-1,1");
    }

    /// <summary>一件の異常終了の再検査で対照も変異も成功すれば、検出にも生存にも数えず行を未観測とすること</summary>
    [Test]
    public async Task A_single_test_exit_that_does_not_repeat_remains_unjudged()
    {
        using var run = Crashing(new Dictionary<string, string[]>());
        using var isolation = new IsolationRuns(
            run.Launch,
            Roster,
            true,
            run.Deadlines,
            1,
            new MemoryAdmission(null)
        );
        var adjudication = new CrashAdjudication(isolation, Roster, detectionMatrix: true);
        var plan = new MutantPlan(
            new MutantId(1),
            new MutantExecution.Isolated([new(2)], BudgetMs)
        );

        var outcome = await adjudication.AdjudicateAsync(plan, CancellationToken.None);

        var detail = outcome.Verdict
            is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure failure }
            ? failure.Detail
            : "";
        await Assert.That(detail).Contains("exit did not reproduce");
        await Assert.That(outcome.Detection!.NotRun.Single()).IsEqualTo(new TestIndex(2));
        await Assert.That(outcome.Detection.Failed).IsEmpty();
    }

    /// <summary>共有 worker だけが落ち、新規 process では落ちない変異は、新規 process の判定を採ること</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_shared_crash_that_does_not_recur_in_a_fresh_process_takes_the_isolated_verdict()
    {
        using var run = Crashing(
            new Dictionary<string, string[]> { [ScriptedWorkerRun.SharedKey(1)] = [] }
        );

        var execution = await run.ExecuteAsync(Roster, Resident(1, 0, 1, 2, 3));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(execution.IsolatedMutants()).IsEquivalentTo([1]);
    }

    /// <summary>検出行列を求める走行では、落とすテストだけを失敗、他のテストを未実行とする行を残すこと</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_crash_in_a_detection_matrix_run_records_the_crashing_test_as_the_only_failure()
    {
        using var run = Crashing(
            new Dictionary<string, string[]>
            {
                [ScriptedWorkerRun.SharedKey(1)] = [CrashingTest],
                [ScriptedWorkerRun.IsolatedKey(1)] = [CrashingTest],
            }
        );

        var execution = await run.ExecuteDetectionMatrixAsync(Roster, Resident(1, 0, 1, 2, 3));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed(CrashingTest));
        await Assert.That(execution.Row(1).Failed.Select(index => index.Value)).IsEquivalentTo([2]);
        await Assert
            .That(string.Join(',', execution.Row(1).NotRun.Select(index => index.Value)))
            .IsEqualTo("0,1,3");
    }

    /// <summary>落ちない run には全テストの成功を返す、異常終了の台本の実行</summary>
    private static ScriptedWorkerRun Crashing(IReadOnlyDictionary<string, string[]> crashes) =>
        ScriptedWorkerRun.WithCrashes(
            crashes,
            ScriptedWorkerRun.IsolatedAnswer(ControlId, Survived()),
            ScriptedWorkerRun.IsolatedAnswer(1, Survived())
        );

    /// <summary>隔離 process が受けた run の、変異の連番と要求したテストの記録</summary>
    private static string[] Requested(ScriptedExecution execution) =>
        execution
            .IsolatedRuns()
            .Select(call => $"{call.MutantId}:{string.Join(',', call.TestIds)}")
            .ToArray();

    /// <summary>共有 worker で実行する計画の組み立て</summary>
    private static MutantPlan Resident(int mutantId, params int[] tests) =>
        new(
            new MutantId(mutantId),
            new MutantExecution.Resident(
                tests.Select(test => new TestIndex(test)).ToArray(),
                BudgetMs
            )
        );

    /// <summary>全テストが成功した、到達済みの run 応答</summary>
    private static WorkerResponse.RunCompleted Survived() =>
        new(WorkerContract.OutcomeSurvived, null, 1, 1, true);
}
