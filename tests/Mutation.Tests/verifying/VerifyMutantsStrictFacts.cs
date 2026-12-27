using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class VerifyMutantsFacts
{
    /// <summary>strict が 被覆されない変異も即時の未被覆にせず 織り込めた全変異を新規 host で実行すること</summary>
    /// <remarks>連番 0 は static で除外 1 は無効化 2 は被覆される 3 は被覆されない</remarks>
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

    /// <summary>判定し直しで検出と未検出が食い違った変異だけが未判定になり、記録には判定し直しで決めた判定だけを追記し、判定し直しは全名簿を逆の順に並べた新規 process で行い、件数を通知すること</summary>
    [Test]
    public async Task A_verdict_that_flips_on_the_reversed_recheck_becomes_unstable()
    {
        var mutants = new[] { FakePipeline.MutantOf(0), FakePipeline.MutantOf(1) };
        var calls = 0;
        var pipeline = new FakePipeline("Target")
        {
            Mutants = mutants,
            Baseline = new BaselineProfile(
                [new(new(0), "first", 1), new(new(1), "second", 1)],
                new TestRoster(["first", "second"], [1, 1]),
                FakePipeline.ProfileOf(mutants).Coverage,
                2
            ),
            OnControlled = (plans, control) =>
            {
                var pass = ++calls;
                return Settling(
                    plans,
                    control,
                    plan =>
                        pass == 1 && plan.MutantId.Value == 0
                            ? new MutantVerdict.Survived()
                            : new MutantVerdict.Killed("second")
                );
            },
        };

        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict with { Recheck = true }, progress: progress);

        await Assert
            .That(progress.OfType<RunProgress.VerdictsRechecked>().Single())
            .IsEqualTo(new RunProgress.VerdictsRechecked(2, 1));
        await Assert
            .That(result.Verdicts[mutants[0].Id])
            .IsEqualTo(
                new MutantVerdict.Unjudged(new UnjudgedCause.Unstable("Survived", "Killed"))
            );
        await Assert
            .That(pipeline.Appended)
            .IsEquivalentTo(result.Verdicts.Select(pair => (pair.Key, pair.Value)));
        await Assert
            .That(result.Verdicts[mutants[1].Id])
            .IsEqualTo(new MutantVerdict.Killed("second"));
        var first = pipeline
            .Executed[0][0]
            .Execution.IsolatedSlice.TestOrder.Select(test => test.Value)
            .ToArray();
        var recheck = pipeline.Executed[1][0].Execution;
        await Assert.That(recheck is MutantExecution.Isolated).IsTrue();
        await Assert
            .That(recheck.IsolatedSlice.TestOrder.Select(test => test.Value).ToArray())
            .IsEquivalentTo(
                first.Reverse().ToArray(),
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    /// <summary>判定し直しの前か途中で取り消された走行は、判定し直していない変異を一回目の判定で報告も記録もせず、判定し直した変異だけを残すこと</summary>
    /// <param name="pass">取り消しが届く実行の回</param>
    /// <param name="executed">実行の回数</param>
    /// <param name="settled">判定し直しまで済んだ変異の件数</param>
    [Test]
    [Arguments(1, 1, 0)]
    [Arguments(2, 2, 1)]
    public async Task A_cancelled_recheck_keeps_only_the_verdicts_it_confirmed(
        int pass,
        int executed,
        int settled
    )
    {
        using var cancellation = new CancellationTokenSource();
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [FakePipeline.MutantOf(0), FakePipeline.MutantOf(1)],
        };
        pipeline.OnControlled = (plans, control) =>
        {
            var last = pipeline.Executed.Count == 2;
            if (pipeline.Executed.Count == pass)
            {
                cancellation.Cancel();
            }

            return Settling(
                plans,
                control,
                plan =>
                    last && plan.MutantId.Value == 1
                        ? new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted())
                        : new MutantVerdict.Survived()
            );
        };
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(
            Strict with
            {
                Recheck = true,
            },
            progress: progress,
            cancellation: cancellation.Token
        );

        await Assert.That(pipeline.Executed.Count).IsEqualTo(executed);
        await Assert
            .That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Survived))
            .IsEqualTo(settled);
        await Assert
            .That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Unjudged))
            .IsEqualTo(2 - settled);
        await Assert
            .That(pipeline.Appended.Count(entry => entry.Verdict is not MutantVerdict.Unjudged))
            .IsEqualTo(settled);
        await Assert
            .That(
                progress
                    .OfType<RunProgress.VerdictsRechecked>()
                    .Select(recheck => (recheck.Rechecked, recheck.Unstable))
            )
            .IsEquivalentTo(Enumerable.Repeat((settled, 0), settled));
    }

    /// <summary>判定し直しが runner の失敗で終わった変異は、一回目の判定を採らず、それを理由に未判定になること</summary>
    [Test]
    public async Task A_recheck_that_did_not_settle_leaves_the_mutant_unjudged()
    {
        var pipeline = new FakePipeline("Target") { Mutants = [FakePipeline.MutantOf(0)] };
        pipeline.OnExecute = plans =>
            FakePipeline.Verdicts(
                plans,
                _ =>
                    pipeline.Executed.Count == 1
                        ? new MutantVerdict.Survived()
                        : new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("worker"))
            );
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict with { Recheck = true }, progress: progress);

        await Assert
            .That(result.Verdicts.Values.Single())
            .IsEqualTo(
                new MutantVerdict.Unjudged(
                    new UnjudgedCause.RunnerFailure(
                        "the recheck of the Survived verdict did not settle"
                    )
                )
            );
        await Assert
            .That(progress.OfType<RunProgress.VerdictsRechecked>().Single())
            .IsEqualTo(new RunProgress.VerdictsRechecked(1, 1));
    }

    /// <summary>実行で検出か未検出と決まった変異が無ければ、判定し直しを起動せず、決まらなかった判定をそのまま記録すること</summary>
    [Test]
    public async Task A_recheck_without_settled_verdicts_runs_nothing()
    {
        MutantVerdict failed = new MutantVerdict.Unjudged(
            new UnjudgedCause.RunnerFailure("worker")
        );
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [FakePipeline.MutantOf(0)],
            OnControlled = (plans, control) => Settling(plans, control, _ => failed),
        };
        var progress = new List<RunProgress>();

        await pipeline.JudgeAsync(Strict with { Recheck = true }, progress: progress);

        await Assert.That(pipeline.Executed.Count).IsEqualTo(1);
        await Assert.That(pipeline.Appended).IsEquivalentTo([(new MutantId(0), failed)]);
        await Assert.That(progress.OfType<RunProgress.VerdictsRechecked>()).IsEmpty();
    }

    /// <summary>strict の生存の再検証が 既に新規 host の判定なので 二度目の実行を求めないこと</summary>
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

    /// <summary>計画ごとの判定を、確定した時点で伝えてから返す実行の結果</summary>
    private static OrchestrationResult Settling(
        IReadOnlyList<MutantPlan> plans,
        ExecutionControl control,
        Func<MutantPlan, MutantVerdict> verdict
    )
    {
        foreach (var plan in plans)
        {
            control.Settled(plan.MutantId, verdict(plan));
        }

        return FakePipeline.Verdicts(plans, verdict);
    }

    /// <summary>既定の strict の制御</summary>
    private static ExecutionSettings Strict { get; } =
        new(1, ValidateSurvivors: false, ExcludeStatic: false, DetectionMatrix: false);
}
