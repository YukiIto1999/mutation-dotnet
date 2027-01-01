using Mutation.Domain;
using TUnit.Core;
using static Mutation.Tests.TimeoutScript;

namespace Mutation.Tests;

/// <summary>一つの変異が期限切れと worker の異常終了の両方を見せるときの判定の検査</summary>
/// <remarks>終わらない再帰で機の混み具合によって入れ替わるのは期限に届くのと stack を使い切って process が落ちるのとの順</remarks>
[NotInParallel]
public sealed class TestingOrchestratorOverrunCrashFacts
{
    /// <summary>名簿の二番目のテスト名</summary>
    private const string SubTest = "Calc.Sub";

    /// <summary>共有の実行が期限を超えた場合にその後の再実行が測り直した予算で落ちればテストを絞って検出にすること</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_timeout_whose_re_run_crashes_is_narrowed_to_the_crashing_test()
    {
        using var run = Scripted(
            new Dictionary<string, int>
            {
                [ScriptedWorkerRun.SharedKey(1)] = ScriptedWorkerRun.NeverAnswers,
            },
            BudgetOnly,
            ScriptedWorkerRun.IsolatedAnswer(ControlId, Survived()),
            ScriptedWorkerRun.IsolatedAnswer(1, Survived())
        );
        run.AddCrashes(
            new Dictionary<string, string[]> { [ScriptedWorkerRun.IsolatedKey(1)] = [SubTest] }
        );

        var execution = await run.ExecuteAsync(Roster, Resident(1, 0, 1));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed(SubTest));
        await Assert.That(string.Join(',', execution.IsolatedMutants())).IsEqualTo("-1,1,-1,1,1");
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>落ちた変異をテストの半分で走らせ直して対照から作り直した期限を超えれば timeout の検出にすること</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_crash_whose_narrowed_run_exceeds_the_remeasured_budget_is_a_timeout()
    {
        using var run = Scripted(
            new Dictionary<string, int>
            {
                [ScriptedWorkerRun.Nth(ScriptedWorkerRun.IsolatedKey(1), 2)] = int.MaxValue,
                [$"{ScriptedWorkerRun.IsolatedKey(1)}:{AddTest}"] = ScriptedWorkerRun.NeverAnswers,
            },
            BudgetOnly,
            ScriptedWorkerRun.IsolatedAnswer(ControlId, Survived())
        );
        run.AddCrashes(
            new Dictionary<string, string[]>
            {
                [ScriptedWorkerRun.SharedKey(1)] = [],
                [ScriptedWorkerRun.IsolatedKey(1)] = [AddTest, SubTest],
            }
        );

        var execution = await run.ExecuteDetectionMatrixAsync(Roster, Resident(1, 0, 1));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.TimedOut());
        await Assert.That(string.Join(',', execution.IsolatedMutants())).IsEqualTo("1,-1,1");
        await Assert
            .That(string.Join(',', execution.Row(1).NotRun.Select(index => index.Value)))
            .IsEqualTo("0,1");
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }
}
