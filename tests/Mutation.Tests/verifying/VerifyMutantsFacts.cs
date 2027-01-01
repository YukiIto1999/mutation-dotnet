using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>一対象の workflow が実行前に決まる判定と実行の判定を合わせること・生存の再検証・検査の方式の違いの検査</summary>
public sealed partial class VerifyMutantsFacts
{
    /// <summary>review で即時の未被覆と static 除外の判定が実行した変異の判定と並び一括の compile で無効化した変異は単体の source での判定に回すこと</summary>
    /// <remarks>
    /// 連番 0 は static で除外
    /// 連番 1 は無効化
    /// 連番 2 は被覆されて検出
    /// 連番 3 は被覆されない変異
    /// この環境に基準経路は無いので 1 は未判定のまま
    /// </remarks>
    [Test]
    public async Task Mutants_settled_before_execution_keep_their_verdicts_beside_the_executed_ones_in_review()
    {
        var excluded = FakePipeline.MutantOf(0) with { InStaticContext = true };
        var covered = FakePipeline.MutantOf(2);
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [excluded, FakePipeline.MutantOf(1), covered, FakePipeline.MutantOf(3)],
            CompileErrors = new HashSet<MutantId> { new(1) },
            Baseline = FakePipeline.ProfileOf([covered]),
        };

        var result = await pipeline.JudgeAsync(FakePipeline.Review with { ExcludeStatic = true });

        await Assert
            .That(
                result.Verdicts.OrderBy(pair => pair.Key.Value).Select(pair => pair.Value).ToArray()
            )
            .IsEquivalentTo(
                new MutantVerdict[]
                {
                    new MutantVerdict.Ignored(),
                    NotReplayable,
                    new MutantVerdict.Killed(FakePipeline.TestName),
                    new MutantVerdict.NoCoverage(),
                },
                CollectionOrdering.Matching
            );
        await Assert
            .That(pipeline.Executed.Single().Select(plan => plan.MutantId.Value).ToArray())
            .IsEquivalentTo([2]);
    }

    /// <summary>前回の検出テストを先に回す review の指定が前回の記録を読んで実行の順序へ渡すこと</summary>
    [Test]
    public async Task Review_with_prior_killers_first_reads_the_prior_killers()
    {
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [FakePipeline.MutantOf(0)],
            OnPriorKillers = mutants => mutants.ToDictionary(m => m.Id, _ => "test-0"),
        };

        await pipeline.JudgeAsync(
            new ExecutionSettings(
                1,
                false,
                false,
                false,
                VerificationMode.Review,
                PriorKillersFirst: true
            )
        );
        await pipeline.JudgeAsync(FakePipeline.Review);

        await Assert.That(pipeline.PriorKillersRead).IsEqualTo(1);
    }

    /// <summary>review の生存の再検証を求めた走行が生存した変異だけを新規 process の実行形で実行し直すこと</summary>
    /// <remarks>連番 0 は検出 1 と 2 は共有の実行で生存</remarks>
    [Test]
    public async Task Survivors_alone_are_run_again_in_fresh_processes_when_validation_is_requested()
    {
        var pipeline = SurvivorsPipeline();

        await pipeline.JudgeAsync(Validating);

        await Assert.That(pipeline.Executed.Count).IsEqualTo(2);
        await Assert
            .That(pipeline.Executed[1].Select(plan => plan.MutantId.Value).ToArray())
            .IsEquivalentTo([1, 2]);
        await Assert
            .That(pipeline.Executed[1].All(plan => plan.Execution is MutantExecution.Isolated))
            .IsTrue();
    }

    /// <summary>新規 process の実行で検出された生存が検出になり他の変異の判定は変わらないこと</summary>
    /// <remarks>
    /// 連番 1 は再検証で検出
    /// 連番 2 は再検証でも生存
    /// 連番 0 は再検証の対象外
    /// </remarks>
    [Test]
    public async Task A_survivor_detected_by_the_fresh_process_becomes_detected_and_the_other_verdicts_stay()
    {
        var pipeline = SurvivorsPipeline();

        var result = await pipeline.JudgeAsync(Validating);

        await Assert
            .That(
                result.Verdicts.OrderBy(pair => pair.Key.Value).Select(pair => pair.Value).ToArray()
            )
            .IsEquivalentTo(
                new MutantVerdict[]
                {
                    new MutantVerdict.Killed(FakePipeline.TestName),
                    new MutantVerdict.Killed("fresh"),
                    new MutantVerdict.Survived(),
                },
                CollectionOrdering.Matching
            );
    }

    /// <summary>被覆外のテストが共有値を通して検出する変異の再検証</summary>
    [Test]
    public async Task A_validated_survivor_can_be_killed_by_a_test_that_reads_another_tests_result()
    {
        var mutant = FakePipeline.MutantOf(0);
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [mutant],
            Baseline = new BaselineProfile(
                [new(new(0), "writer", 1), new(new(1), "reader", 5)],
                new TestRoster(["writer", "reader"], [1, 1]),
                FakePipeline.ProfileOf([mutant]).Coverage,
                7
            ),
            OnExecute = plans => FakePipeline.Verdicts(plans, RunStatefulTests),
        };

        var result = await pipeline.JudgeAsync(Validating);

        await Assert.That(result.Verdicts[mutant.Id]).IsEqualTo(new MutantVerdict.Killed("reader"));
    }

    /// <summary>被覆外の検査で共有値を書くテストと共有値を読むテストを計画の順に辿った判定</summary>
    private static MutantVerdict RunStatefulTests(MutantPlan plan)
    {
        var written = false;
        foreach (var index in plan.Execution.ResidentSlice.TestOrder.Select(test => test.Value))
        {
            switch (index)
            {
                case 0:
                    written = true;
                    break;
                case 1 when written:
                    return new MutantVerdict.Killed("reader");
            }
        }
        return new MutantVerdict.Survived();
    }

    /// <summary>review で生存の再検証を求める実行と判定の制御</summary>
    private static ExecutionSettings Validating { get; } =
        FakePipeline.Review with
        {
            ValidateSurvivors = true,
        };

    /// <summary>三件の変異を持ち共有の実行では連番 0 だけが検出され新規 process では連番 1 だけが検出される環境</summary>
    private static FakePipeline SurvivorsPipeline()
    {
        var mutants = new[]
        {
            FakePipeline.MutantOf(0),
            FakePipeline.MutantOf(1),
            FakePipeline.MutantOf(2),
        };
        return new FakePipeline("Target")
        {
            Mutants = mutants,
            OnExecute = plans => FakePipeline.Verdicts(plans, Verdict),
        };
    }

    /// <summary>実行形と連番による台本の判定</summary>
    private static MutantVerdict Verdict(MutantPlan plan) =>
        (plan.Execution is MutantExecution.Isolated, plan.MutantId.Value) switch
        {
            (false, 0) => new MutantVerdict.Killed(FakePipeline.TestName),
            (true, 1) => new MutantVerdict.Killed("fresh"),
            _ => new MutantVerdict.Survived(),
        };

    /// <summary>基準経路の無い環境で単体の source に回した変異が留まる未判定</summary>
    private static MutantVerdict NotReplayable { get; } =
        new MutantVerdict.Unjudged(
            new UnjudgedCause.RunnerFailure("単体の source でこの変異を再現できない")
        );
}
