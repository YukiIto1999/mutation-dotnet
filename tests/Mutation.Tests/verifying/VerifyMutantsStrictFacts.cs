using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class VerifyMutantsFacts
{
    /// <summary>strict が被覆されない変異も即時の未被覆にせず織り込めた全変異を新規 host で実行すること</summary>
    /// <remarks>
    /// 連番 0 は static で除外
    /// 連番 1 は無効化
    /// 連番 2 は被覆される変異
    /// 連番 3 は被覆されない変異
    /// </remarks>
    [Test]
    public async Task Strict_runs_every_valid_mutant_in_a_fresh_host_and_settles_nothing_from_coverage()
    {
        var excluded = FakePipeline.MutantOf(0) with { InStaticContext = true };
        var covered = FakePipeline.MutantOf(2);
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [excluded, FakePipeline.MutantOf(1), covered, FakePipeline.MutantOf(3)],
            CompileErrors = new HashSet<MutantId> { new(1) },
            Baseline = FakePipeline.ProfileOf([covered]),
        };

        var result = await pipeline.JudgeAsync(Strict with { ExcludeStatic = true });

        var plans = pipeline.Executed.Single();
        await Assert
            .That(plans.Select(plan => plan.MutantId.Value).ToArray())
            .IsEquivalentTo([2, 3]);
        await Assert
            .That(
                plans.All(plan => plan.Execution is MutantExecution.Isolated { TestOrder.Count: 1 })
            )
            .IsTrue();
        await Assert
            .That(plans.Select(plan => plan.NoCoverageIfUnreached).ToArray())
            .IsEquivalentTo([false, true]);
        await Assert.That(result.Verdicts.Values.OfType<MutantVerdict.NoCoverage>()).IsEmpty();
        await Assert.That(result.Verdicts[new MutantId(0)]).IsEqualTo(new MutantVerdict.Ignored());
    }

    /// <summary>strict の生存の再検証では既に新規 host の判定なので二度目の実行を求めないこと</summary>
    [Test]
    public async Task Strict_survivors_are_not_run_twice_when_validation_is_requested()
    {
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [FakePipeline.MutantOf(0)],
            OnExecute = plans => FakePipeline.Verdicts(plans, _ => new MutantVerdict.Survived()),
        };

        await pipeline.JudgeAsync(Strict with { ValidateSurvivors = true });

        await Assert.That(pipeline.Executed.Count).IsEqualTo(1);
    }

    /// <summary>既定の strict の制御</summary>
    internal static ExecutionSettings Strict { get; } =
        new(1, ValidateSurvivors: false, ExcludeStatic: false, DetectionMatrix: false);
}
