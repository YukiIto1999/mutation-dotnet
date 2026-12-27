using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>期限を超えた変異の対照を待つ長さと、測り直した予算の検査</summary>
public sealed class TimeoutJudgementFacts
{
    /// <summary>対照は、短いテスト列でも一時の停止を越えて待ち、長いテスト列では予算に比例して待つこと</summary>
    /// <param name="budgetMs">変異一件の実行時間予算</param>
    /// <param name="ceilingMs">対照を待つ長さ</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments(7_000.0, 300_000.0)]
    [Arguments(60_000.0, 300_000.0)]
    [Arguments(200_000.0, 1_000_000.0)]
    public async Task A_control_run_is_awaited_longer_than_the_mutant_budget(
        double budgetMs,
        double ceilingMs
    )
    {
        await Assert.That(TimeoutJudgement.ControlCeiling(budgetMs)).IsEqualTo(ceilingMs);
    }

    /// <summary>対照が基準より遅ければその所要時間から予算を作り直し、速くても最初の予算を縮めないこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task The_remeasured_budget_follows_a_slow_control_and_never_shrinks()
    {
        var budget = MutantScheduler.TimeBudget(10_000);

        await Assert
            .That(TimeoutJudgement.Rebudget(budget, 50_000))
            .IsEqualTo(MutantScheduler.TimeBudget(50_000));
        await Assert.That(TimeoutJudgement.Rebudget(budget, 1_000)).IsEqualTo(budget);
    }
}
