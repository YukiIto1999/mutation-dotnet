using System.Diagnostics;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

internal sealed partial class TargetRun
{
    /// <summary>baseline 観測から判定確定までの遂行</summary>
    /// <remarks>元のテストが全件成功しなければ変異のもとでの失敗を元からの失敗と見分けられないのでどの変異も検査せず対象の失敗として処理</remarks>
    private async Task<Result<TargetResult, PipelineFailure>> TestAsync(
        PipelineSession session,
        TargetLayout layout,
        PreparedTarget target,
        MutatedArtifact artifact,
        WorkerLaunchPlan launch
    )
    {
        var started = Stopwatch.GetTimestamp();
        var observed = await workerRuns
            .ObserveAsync(
                launch,
                session.Request.Execution.BaselineConcurrency,
                session.Request.Execution.Mode,
                !session.Request.Execution.DetectionMatrix,
                session.Cancellation
            )
            .ConfigureAwait(false);
        if (
            !session.Cancellation.IsCancellationRequested
            && Replaced(target, InputScope.Deployed) is { } redeployed
        )
        {
            return Result.Failed<PipelineFailure>(redeployed);
        }

        if (observed.IsFailed(out var baselineFailure, out var baseline))
        {
            return session.Cancellation.IsCancellationRequested
                ? Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted())
                : baselineFailure;
        }

        var baselineMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        session.Progress(
            new RunProgress.BaselineCompleted(
                baselineMs,
                baseline.Tests.Count,
                baseline.WalkAbsence
            )
            {
                ExcludedByTrait = baseline.ExcludedTests,
            }
        );
        return Result.Succeeded(
            await JudgeAsync(
                    new Judging(
                        session,
                        layout,
                        target,
                        artifact,
                        baseline,
                        artifact.Assembly is null ? null : launch
                    )
                    {
                        BaselineMs = baselineMs,
                    }
                )
                .ConfigureAwait(false)
        );
    }
}
