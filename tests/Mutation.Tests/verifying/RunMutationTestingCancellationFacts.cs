using Mutation.Domain;
using Mutation.Application;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>取り消しを受けた走行が対象ごとに何を始め何を始めないかと 基準実行の失敗の帰結の検査</summary>
/// <remarks>資源に触れない port の代役の途中で取り消しを発し 対象の帰結と代役への呼び出しを見る</remarks>
public sealed class RunMutationTestingCancellationFacts
{
    /// <summary>取り消しの時点でまだ検査に取りかからない対象が 前回の保存との照合にも入らず中断になること</summary>
    /// <remarks>二件目の対象は前回の保存と完全一致するので 照合に入れば再構築されて完了になる</remarks>
    [Test]
    public async Task A_target_not_yet_started_when_the_run_is_cancelled_is_interrupted_without_consulting_its_snapshot()
    {
        using var cancellation = new CancellationTokenSource();
        var profile = FakePipeline.ProfileOf([FakePipeline.MutantOf(0)]);
        var pipeline = new FakePipeline("First", "Second")
        {
            Baseline = profile,
            OnObserve = _ =>
            {
                cancellation.Cancel();
                return Result.Succeeded(profile);
            },
            OnRebuild = name => name == "Second" ? FakePipeline.RebuiltResult(name, [FakePipeline.MutantOf(0)]) : null,
        };

        var outcomes = await RunAsync(pipeline, withBaseline: true, cancellation.Token);

        await Assert.That(outcomes[0] is TargetOutcome.Completed).IsTrue();
        await Assert.That(outcomes[1] is TargetOutcome.Failed { Target: "Second", Failure: PipelineFailure.Interrupted }).IsTrue();
        await Assert.That(pipeline.Consulted.ToArray()).IsEquivalentTo(["First"]);
    }

    /// <summary>前回の保存の照合の最中に取り消しを受けた対象が 変異を生成せず中断になること</summary>
    [Test]
    public async Task A_cancellation_during_the_snapshot_check_stops_the_target_before_it_generates_mutants()
    {
        using var cancellation = new CancellationTokenSource();
        var pipeline = new FakePipeline("Only")
        {
            OnRebuild = _ =>
            {
                cancellation.Cancel();
                return null;
            },
        };

        var outcomes = await RunAsync(pipeline, withBaseline: true, cancellation.Token);

        await Assert.That(outcomes.Single() is TargetOutcome.Failed { Failure: PipelineFailure.Interrupted }).IsTrue();
        await Assert.That(pipeline.Generated).IsEmpty();
    }

    /// <summary>取り消しの無い走行の基準実行の失敗が その失敗のまま対象の帰結になること</summary>
    [Test]
    public async Task A_baseline_failure_without_a_cancellation_is_the_outcome_of_the_target()
    {
        var pipeline = new FakePipeline("Only") { OnObserve = _ => Failing("baseline worker did not open") };

        var outcomes = await RunAsync(pipeline, withBaseline: false, CancellationToken.None);

        await Assert.That(outcomes.Single() is TargetOutcome.Failed { Failure: PipelineFailure.WorkerFailed { Reason: "baseline worker did not open" } })
            .IsTrue();
        await Assert.That(pipeline.Executed).IsEmpty();
    }

    /// <summary>単体検査側に Pending が残らなくても基準実行の失敗で完了としないこと</summary>
    [Test]
    public async Task A_fallback_with_no_pending_mutants_does_not_mask_the_baseline_failure()
    {
        const string reason = "baseline worker did not open";
        var pipeline = new FakePipeline("Only")
        {
            Mutants = [FakePipeline.MutantOf(0) with { InStaticContext = true }],
            CompileErrors = new HashSet<MutantId> { new(0) },
            OnObserve = _ => Failing(reason),
        };
        var request = pipeline.Request(execution: FakePipeline.Review with { ExcludeStatic = true });
        var run = await pipeline.Workflow.ExecuteAsync(request, _ => { }, CancellationToken.None);

        await Assert.That(run.IsFailed(out _, out var value)).IsFalse();
        var result = value!;
        await Assert.That(result.Completed.Single().Verdicts[new MutantId(0)]).IsEqualTo(new MutantVerdict.Ignored());
        await Assert.That(result.UnjudgedCount).IsEqualTo(0);
        await Assert.That(result.Failures.Single().Failure).IsEqualTo(new PipelineFailure.WorkerFailed(reason));
        await Assert.That(result.IsComplete).IsFalse();
    }

    /// <summary>取り消しで止まった基準実行の失敗が 失敗でなく中断として対象の帰結になること</summary>
    /// <param name="hasFallback">単体検査へ渡せる候補の有無</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_baseline_stopped_by_the_cancellation_is_an_interruption_of_the_target(bool hasFallback)
    {
        using var cancellation = new CancellationTokenSource();
        var pipeline = new FakePipeline("Only")
        {
            CompileErrors = hasFallback ? new HashSet<MutantId> { new(0) } : new HashSet<MutantId>(),
            OnObserve = _ =>
            {
                cancellation.Cancel();
                return Failing("baseline worker was stopped");
            },
        };

        var outcomes = await RunAsync(pipeline, withBaseline: false, cancellation.Token);

        await Assert.That(outcomes.Single() is TargetOutcome.Failed { Failure: PipelineFailure.Interrupted }).IsTrue();
        await Assert.That(pipeline.Executed).IsEmpty();
        await Assert.That(pipeline.Saved).IsEmpty();
    }

    /// <summary>基準実行の失敗の結果</summary>
    private static Result<BaselineProfile, PipelineFailure> Failing(string reason) =>
        Result.Failed<PipelineFailure>(new PipelineFailure.WorkerFailed(reason));

    /// <summary>一回の review の走行と 成功したときの対象ごとの帰結</summary>
    /// <remarks>前回の保存との照合は review でだけ行うので review で走らせる</remarks>
    private static async Task<IReadOnlyList<TargetOutcome>> RunAsync(
        FakePipeline pipeline,
        bool withBaseline,
        CancellationToken cancellation
    )
    {
        var run = await pipeline.Workflow.ExecuteAsync(pipeline.Request(withBaseline, FakePipeline.Review), _ => { }, cancellation);
        await Assert.That(run.IsFailed(out _, out var result)).IsFalse();
        return result!.Outcomes;
    }
}
