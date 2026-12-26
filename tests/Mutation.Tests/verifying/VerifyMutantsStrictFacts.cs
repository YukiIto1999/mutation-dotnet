using Mutation.Domain;
using Mutation.Application;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class VerifyMutantsFacts
{
    /// <summary>strict が 被覆されない変異も即時の未被覆にせず 無効化以外の全変異を新規 host で実行すること</summary>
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

        var result = await new VerifyMutants(pipeline, pipeline).ExecuteAsync(Request(pipeline, Strict with { ExcludeStatic = true }));

        var plans = pipeline.Executed.Single();
        await Assert.That(plans.Select(plan => plan.MutantId.Value).ToArray()).IsEquivalentTo([2, 3]);
        await Assert.That(plans.All(plan => plan.Execution is MutantExecution.Isolated { TestOrder.Count: 1 })).IsTrue();
        await Assert.That(plans.Select(plan => plan.NoCoverageIfUnreached).ToArray()).IsEquivalentTo([false, true]);
        await Assert.That(result.Verdicts.Values.OfType<MutantVerdict.NoCoverage>()).IsEmpty();
        await Assert.That(result.Verdicts[new MutantId(0)]).IsEqualTo(new MutantVerdict.Ignored());
    }

    /// <summary>strict が継承した判定の一割を切り上げた件数だけ実行し直して一致を確かめ、残りを継承し、前回の検出テストは読まないこと</summary>
    /// <param name="inherited">継承できた判定の件数</param>
    /// <param name="sampled">実行し直す件数</param>
    [Test]
    [Arguments(10, 1)]
    [Arguments(15, 2)]
    public async Task Strict_reruns_a_sample_of_inherited_verdicts_and_keeps_the_rest_when_it_agrees(int inherited, int sampled)
    {
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [.. Enumerable.Range(0, inherited).Select(FakePipeline.MutantOf)],
            OnInherit = mutants => mutants.ToDictionary(m => m.Id, _ => (MutantVerdict)new MutantVerdict.Killed("earlier")),
        };
        var progress = new List<RunProgress>();

        var result = await new VerifyMutants(pipeline, pipeline).ExecuteAsync(BaselineRequest(pipeline, Strict, progress.Add));

        await Assert.That(pipeline.PriorKillersRead).IsEqualTo(0);
        await Assert.That(pipeline.Executed.Single().Count).IsEqualTo(sampled);
        await Assert.That(progress.OfType<RunProgress.VerdictsInherited>().Single().Count).IsEqualTo(inherited - sampled);
        await Assert.That(progress.OfType<RunProgress.InheritanceAudited>().Single()).IsEqualTo(new RunProgress.InheritanceAudited(sampled, 0));
        await Assert.That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Killed { KillerTest: "earlier" })).IsEqualTo(inherited - sampled);
    }

    /// <summary>strict で実行し直した判定が継承した判定と食い違えば、継承をやめて残りの変異も実行すること</summary>
    [Test]
    public async Task Strict_runs_every_mutant_when_an_audited_verdict_disagrees()
    {
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [.. Enumerable.Range(0, 10).Select(FakePipeline.MutantOf)],
            OnInherit = mutants => mutants.ToDictionary(m => m.Id, _ => (MutantVerdict)new MutantVerdict.Survived()),
        };
        var progress = new List<RunProgress>();

        var result = await new VerifyMutants(pipeline, pipeline).ExecuteAsync(BaselineRequest(pipeline, Strict, progress.Add));

        await Assert.That(pipeline.Executed.Select(plans => plans.Count).ToArray()).IsEquivalentTo([1, 9]);
        await Assert.That(progress.OfType<RunProgress.InheritanceAudited>().Single()).IsEqualTo(new RunProgress.InheritanceAudited(1, 1));
        await Assert.That(result.Verdicts.Values.All(verdict => verdict is MutantVerdict.Killed { KillerTest: FakePipeline.TestName })).IsTrue();
    }

    /// <summary>判定し直しで検出と未検出が食い違った変異だけが未判定になり、判定し直しは全名簿を逆の順に並べた新規 process で行い、件数を通知すること</summary>
    [Test]
    public async Task A_verdict_that_flips_on_the_reversed_recheck_becomes_unstable()
    {
        var mutants = new[] { FakePipeline.MutantOf(0), FakePipeline.MutantOf(1) };
        var calls = 0;
        var pipeline = new FakePipeline("Target")
        {
            Mutants = mutants,
            Baseline = new BaselineProfile(
                [new(new(0), "first", 1, true), new(new(1), "second", 1, true)],
                new TestRoster(["first", "second"], [1, 1]),
                FakePipeline.ProfileOf(mutants).Coverage, 2),
            OnExecute = plans =>
            {
                var pass = ++calls;
                return FakePipeline.Verdicts(plans, plan => pass == 1 && plan.MutantId.Value == 0
                    ? new MutantVerdict.Survived()
                    : new MutantVerdict.Killed("second"));
            },
        };

        var progress = new List<RunProgress>();

        var result = await new VerifyMutants(pipeline, pipeline).ExecuteAsync(Request(pipeline, Strict with { Recheck = true }) with { Progress = progress.Add });

        await Assert.That(progress.OfType<RunProgress.VerdictsRechecked>().Single()).IsEqualTo(new RunProgress.VerdictsRechecked(2, 1));
        await Assert.That(result.Verdicts[mutants[0].Id]).IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.Unstable("Survived", "Killed")));
        await Assert.That(result.Verdicts[mutants[1].Id]).IsEqualTo(new MutantVerdict.Killed("second"));
        var first = pipeline.Executed[0][0].Execution.IsolatedSlice.TestOrder.Select(test => test.Value).ToArray();
        var recheck = pipeline.Executed[1][0].Execution;
        await Assert.That(recheck is MutantExecution.Isolated).IsTrue();
        await Assert.That(recheck.IsolatedSlice.TestOrder.Select(test => test.Value).ToArray()).IsEquivalentTo(first.Reverse().ToArray(), TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>実行で検出か未検出と決まった変異が無ければ、判定し直しを起動しないこと</summary>
    [Test]
    public async Task A_recheck_without_settled_verdicts_runs_nothing()
    {
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [FakePipeline.MutantOf(0)],
            OnExecute = plans => FakePipeline.Verdicts(plans, _ => new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("worker"))),
        };
        var progress = new List<RunProgress>();

        await new VerifyMutants(pipeline, pipeline).ExecuteAsync(Request(pipeline, Strict with { Recheck = true }) with { Progress = progress.Add });

        await Assert.That(pipeline.Executed.Count).IsEqualTo(1);
        await Assert.That(progress.OfType<RunProgress.VerdictsRechecked>()).IsEmpty();
    }

    /// <summary>strict の基準実行が全テストに成功していなければ 何も実行せず 有効な変異を理由付きの未判定にすること</summary>
    [Test]
    public async Task Strict_leaves_mutants_unjudged_after_a_baseline_with_a_failing_test()
    {
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [FakePipeline.MutantOf(0), FakePipeline.MutantOf(1)],
            CompileErrors = new HashSet<MutantId> { new(1) },
            Baseline = new BaselineProfile(
                [new TestCaseInfo(new TestIndex(0), FakePipeline.TestName, 1, false)],
                FakePipeline.Roster,
                new CoverageMap(new Dictionary<MutantId, IReadOnlyList<TestIndex>>(), new HashSet<MutantId>(), null),
                1
            ),
        };

        var result = await new VerifyMutants(pipeline, pipeline).ExecuteAsync(Request(pipeline, Strict));

        await Assert.That(pipeline.Executed.Single()).IsEmpty();
        await Assert.That(result.Verdicts[new MutantId(0)] is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure }).IsTrue();
        await Assert.That(result.Verdicts[new MutantId(1)]).IsEqualTo(new MutantVerdict.CompileError());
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

        await new VerifyMutants(pipeline, pipeline).ExecuteAsync(Request(pipeline, Strict with { ValidateSurvivors = true }));

        await Assert.That(pipeline.Executed.Count).IsEqualTo(1);
    }

    /// <summary>既定の strict の制御</summary>
    private static ExecutionSettings Strict { get; } = new(1, ValidateSurvivors: false, ExcludeStatic: false, DetectionMatrix: false);

}
