using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>常駐メモリの上限を超えた変異を際限のない確保の検出と上限の見積もりの不足に分ける境界の検査</summary>
/// <remarks>
/// 台本が決める worker の常駐メモリ
/// 上限の見張り・上限を超えた process の停止・対照と再実行は本物の実行を通す処理
/// </remarks>
[NotInParallel]
public sealed class TestingOrchestratorMemoryFacts
{
    private const string AddTest = "Calc.Add";
    private const double BudgetMs = 30_000;
    private const long Gibibyte = 1L << 30;

    /// <summary>変異の最初の実行に課す上限</summary>
    private const long FirstLimit = Gibibyte;

    /// <summary>
    /// 変異のない対照の常駐メモリ
    /// 最初の上限を超えるので対照に上限を課せば測れない常駐メモリ
    /// </summary>
    private const long ControlPeak = 2 * Gibibyte;

    /// <summary>対照の実測から決め直す上限</summary>
    private const long RemeasuredLimit = 5 * Gibibyte;

    private static readonly TestRoster Roster = new([AddTest, "Calc.Sub"], [10, 10]);

    /// <summary>共有の実行が上限を超えたら上限を課さない対照を測り決め直した上限も超えたときだけその上限を添えた検出にすること</summary>
    /// <param name="rerunGibibytes">再実行の変異が使う常駐メモリ</param>
    /// <param name="detected">決め直した上限を超えた検出になるか(偽なら再実行の応答を採用)</param>
    [Test]
    [Arguments(6, true)]
    [Arguments(4, false)]
    public async Task A_mutant_over_the_limit_is_judged_under_the_limit_the_control_measured(
        int rerunGibibytes,
        bool detected
    )
    {
        using var run = Scripted(
            rerunGibibytes * Gibibyte,
            detected
                ? [ScriptedWorkerRun.SharedKey(1), ScriptedWorkerRun.IsolatedKey(1)]
                : [ScriptedWorkerRun.SharedKey(1)]
        );

        var execution = await run.ExecuteAsync(
            Roster,
            new MutantPlan(new MutantId(1), new MutantExecution.Resident([new(0)], BudgetMs))
        );

        await Assert
            .That(execution.Verdict(1))
            .IsEqualTo(
                detected
                    ? new MutantVerdict.TimedOut(MemoryJudgement.Describe(RemeasuredLimit))
                    : new MutantVerdict.Killed(AddTest)
            );
        await Assert.That(string.Join(',', execution.IsolatedMutants())).IsEqualTo("-1,1");
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>新規 process の実行が上限を超えたときも同じく対照と再実行で確かめること</summary>
    [Test]
    public async Task An_isolated_run_over_the_limit_is_examined_the_same_way()
    {
        using var run = Scripted(6 * Gibibyte, [ScriptedWorkerRun.IsolatedKey(1)]);

        var execution = await run.ExecuteAsync(
            Roster,
            new MutantPlan(
                new MutantId(1),
                new MutantExecution.Isolated([new(0), new(1)], BudgetMs)
            )
        );

        await Assert
            .That(execution.Verdict(1))
            .IsEqualTo(new MutantVerdict.TimedOut(MemoryJudgement.Describe(RemeasuredLimit)));
        await Assert.That(string.Join(',', execution.IsolatedMutants())).IsEqualTo("1,-1,1");
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>共有の変異の実行が最初の上限を超えて対照が最初の上限より大きく育つ台本</summary>
    private static ScriptedWorkerRun Scripted(
        long rerunBytes,
        IReadOnlyCollection<string> silent
    ) =>
        ScriptedWorkerRun.WithScriptedMemory(
            FirstLimit,
            call =>
                call switch
                {
                    { Request: WorkerCall.RunRequest, MutantId: < 0 } => ControlPeak,
                    { Request: WorkerCall.RunRequest, Mode: WorkerCall.SharedMode } => 3 * Gibibyte,
                    { Request: WorkerCall.RunRequest } => rerunBytes,
                    _ => 1,
                },
            silent,
            ScriptedWorkerRun.IsolatedAnswer(
                -1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
            ),
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, AddTest, 1, 1, true)
            )
        );
}
