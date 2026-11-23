using Mutation.Domain;
using Mutation.Application;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>前回の実行の保存を読む走行と 読まない走行の境界の検査</summary>
/// <remarks>
/// 検出行列は被覆する全テストの実行でしか得られないので 前回の判定を使う指定と同時に求められても 保存を読まない
/// strict は別の起動の判定を同じ条件で得たと示せないので 前回の判定を使う指定があっても 保存を読まない
/// </remarks>
public sealed class MutationTestingBaselineFacts
{
    /// <summary>前回の保存を読むのが 継承を求め 検出行列を求めない review の走行だけであること</summary>
    /// <param name="mode">検査の方式</param>
    /// <param name="withBaseline">前回実行の保存から判定を継承する指定</param>
    /// <param name="detectionMatrix">検出行列を求める指定</param>
    /// <param name="reads">前回の保存を読む走行か</param>
    /// <returns>走行まで含む非同期検査</returns>
    [Test]
    [Arguments(VerificationMode.Review, true, false, true)]
    [Arguments(VerificationMode.Review, true, true, false)]
    [Arguments(VerificationMode.Review, false, false, false)]
    [Arguments(VerificationMode.Review, false, true, false)]
    [Arguments(VerificationMode.Strict, true, false, false)]
    [Arguments(VerificationMode.Strict, true, true, false)]
    [Arguments(VerificationMode.Strict, false, false, false)]
    public async Task The_previous_snapshot_is_read_only_by_a_review_baseline_run_that_is_not_a_detection_matrix(
        VerificationMode mode,
        bool withBaseline,
        bool detectionMatrix,
        bool reads
    )
    {
        var pipeline = new FakePipeline("Only");

        var run = await RunAsync(pipeline, withBaseline, new ExecutionSettings(1, false, false, detectionMatrix, mode));

        await Assert.That(run.IsFailed(out _, out _)).IsFalse();
        await Assert.That(pipeline.Consulted.Count > 0).IsEqualTo(reads);
        await Assert.That(pipeline.Inherited > 0).IsEqualTo(reads);
    }

    /// <summary>strict の基準実行が 指定した worker 数にかかわらず一つの worker で発見の順を保ち review は指定の数を使うこと</summary>
    /// <param name="mode">検査の方式</param>
    /// <param name="expected">基準実行が受ける worker 数</param>
    /// <returns>走行まで含む非同期検査</returns>
    [Test]
    [Arguments(VerificationMode.Strict, 1)]
    [Arguments(VerificationMode.Review, 4)]
    public async Task The_strict_baseline_runs_in_one_worker_and_review_uses_the_requested_lanes(VerificationMode mode, int expected)
    {
        var pipeline = new FakePipeline("Only");

        await RunAsync(pipeline, withBaseline: false, new ExecutionSettings(4, false, false, false, mode));

        await Assert.That(pipeline.ObservedConcurrency.Single()).IsEqualTo(expected);
    }

    /// <summary>一対象の一回の変異検査</summary>
    private static async Task<Result<MutationRunResult, PipelineFailure>> RunAsync(
        FakePipeline pipeline,
        bool withBaseline,
        ExecutionSettings execution
    )
    {
        var request = pipeline.Request(withBaseline, execution);
        return await pipeline.Workflow.ExecuteAsync(request, _ => { });
    }
}
