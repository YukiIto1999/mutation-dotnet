using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>前回の実行の保存を読む走行と 読まない走行の境界の検査</summary>
/// <remarks>
/// 検出行列は被覆する全テストの実行でしか得られないので 前回の判定を使う指定と同時に求められても 保存を読まない
/// strict は対照を毎回実行するので 全体の再構築をせず 変異ごとの継承だけを使う
/// </remarks>
public sealed class MutationTestingBaselineFacts
{
    /// <summary>前回の保存から全体を再構築するのは review だけで、変異ごとに継承するのは検出行列を求めない継承の走行であること</summary>
    /// <param name="mode">検査の方式</param>
    /// <param name="withBaseline">前回実行の保存から判定を継承する指定</param>
    /// <param name="detectionMatrix">検出行列を求める指定</param>
    /// <param name="rebuilds">前回の保存から全体の再構築を試みる走行か</param>
    /// <param name="inherits">前回の保存から変異ごとの判定を継承する走行か</param>
    /// <returns>走行まで含む非同期検査</returns>
    [Test]
    [Arguments(VerificationMode.Review, true, false, true, true)]
    [Arguments(VerificationMode.Review, true, true, false, false)]
    [Arguments(VerificationMode.Review, false, false, false, false)]
    [Arguments(VerificationMode.Review, false, true, false, false)]
    [Arguments(VerificationMode.Strict, true, false, false, true)]
    [Arguments(VerificationMode.Strict, true, true, false, false)]
    [Arguments(VerificationMode.Strict, false, false, false, false)]
    public async Task The_previous_snapshot_is_read_only_by_baseline_runs_that_are_not_detection_matrices(
        VerificationMode mode,
        bool withBaseline,
        bool detectionMatrix,
        bool rebuilds,
        bool inherits
    )
    {
        var pipeline = new FakePipeline("Only");

        var run = await RunAsync(
            pipeline,
            withBaseline,
            new ExecutionSettings(1, false, false, detectionMatrix, mode)
        );

        await Assert.That(run.IsFailed(out _, out _)).IsFalse();
        await Assert.That(pipeline.Consulted.Count > 0).IsEqualTo(rebuilds);
        await Assert.That(pipeline.Inherited.Count > 0).IsEqualTo(inherits);
        await Assert
            .That(
                pipeline.Inherited.All(query =>
                    query.Identity
                    == new ReuseIdentity("closure:Only", "fingerprint:Only", "replay:Only")
                )
            )
            .IsTrue();
    }

    /// <summary>
    /// strict の基準実行が 指定した worker 数にかかわらず一つの worker で発見の順を保ち review は指定の数を使うこと。
    /// 被覆を直列に辿るのは検出行列を求めない走行だけで、strict の走行だけが worker を strict で起動すること
    /// </summary>
    /// <param name="mode">検査の方式</param>
    /// <param name="detectionMatrix">検出行列を求める指定</param>
    /// <param name="expected">基準実行が受ける worker 数</param>
    /// <returns>走行まで含む非同期検査</returns>
    [Test]
    [Arguments(VerificationMode.Strict, false, 1)]
    [Arguments(VerificationMode.Review, false, 4)]
    [Arguments(VerificationMode.Review, true, 4)]
    public async Task The_strict_baseline_runs_in_one_worker_and_review_uses_the_requested_lanes(
        VerificationMode mode,
        bool detectionMatrix,
        int expected
    )
    {
        var pipeline = new FakePipeline("Only");

        var run = await RunAsync(
            pipeline,
            withBaseline: false,
            new ExecutionSettings(4, false, false, detectionMatrix, mode)
        );

        await Assert.That(run.IsFailed(out _, out _)).IsFalse();
        await Assert.That(pipeline.Observations.Single()).IsEqualTo((expected, !detectionMatrix));
        await Assert
            .That(pipeline.Launches.Select(launch => launch.Strict).Distinct())
            .IsEquivalentTo([mode == VerificationMode.Strict]);
    }

    /// <summary>変異を一件も生成しなかった対象では、判定に使う観測が無いので基準実行を求めず、対象は完了として残ること</summary>
    /// <returns>走行まで含む非同期検査</returns>
    [Test]
    public async Task A_target_without_mutants_does_not_run_the_baseline()
    {
        var pipeline = new FakePipeline("Empty", "Only") { Mutants = [] };

        var run = await RunAsync(pipeline, withBaseline: false, FakePipeline.Review);

        if (run.IsFailed(out var failure, out var result))
        {
            throw new InvalidOperationException(failure.ToString());
        }

        await Assert.That(pipeline.Generated).IsEquivalentTo(["Empty", "Only"]);
        await Assert.That(pipeline.Observed).IsEmpty();
        await Assert
            .That(result.Completed.Select(target => target.Name))
            .IsEquivalentTo(["Empty", "Only"]);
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
