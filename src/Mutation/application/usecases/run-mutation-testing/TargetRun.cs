using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>対象一件の、継承の照合から判定確定までの遂行</summary>
/// <param name="verifyMutants">対象の変異の判定と保存</param>
/// <param name="workerRuns">worker 実行の port</param>
/// <param name="snapshots">保存と継承の port</param>
/// <param name="reference">元の source と単体変異を再ビルドして検査する経路</param>
internal sealed class TargetRun(
    VerifyMutants verifyMutants,
    IWorkerRuns workerRuns,
    ISnapshots snapshots,
    ReplayReference? reference
)
{
    /// <summary>継承の照合、変異生成、baseline 観測、判定確定の遂行</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="name">置き場と報告で対象を指す名前</param>
    /// <returns>成功なら対象の確定結果、失敗なら中断理由</returns>
    public async Task<Result<TargetResult, PipelineFailure>> ExecuteAsync(
        PipelineSession session,
        PreparedTarget target,
        string name
    )
    {
        var layout = session.Layout.For(name);
        session.Clock.StartPhase();
        if (session.Request.ReuseEnabled && TryRebuild(session, layout, target) is { } reused)
        {
            return Result.Succeeded(reused with { Selection = target.Selection, Subject = target.Subject });
        }

        return await MutateAndTestAsync(session, layout, target).ConfigureAwait(false);
    }

    /// <summary>保存と生成入力が完全一致したときの、前回結果の再利用。一致しなければ不在</summary>
    private TargetResult? TryRebuild(PipelineSession session, TargetLayout layout, PreparedTarget target)
    {
        var rebuilt = snapshots.TryRebuild(
            layout.SnapshotPath,
            target.Identity,
            target.TestAssemblyPath,
            Path.Combine(layout.MutatedDirectory, target.TargetAssemblyName + ".dll"),
            layout.TargetName
        );
        if (rebuilt is not null)
        {
            session.Progress(new RunProgress.SnapshotMatched());
        }

        return rebuilt;
    }

    /// <summary>変異の生成からテスト実行までの後半段階の遂行</summary>
    private async Task<Result<TargetResult, PipelineFailure>> MutateAndTestAsync(
        PipelineSession session,
        TargetLayout layout,
        PreparedTarget target
    )
    {
        if (session.Cancellation.IsCancellationRequested)
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted());
        }

        var compiled = target.Generate(layout.MutatedDirectory);
        if (compiled.IsFailed(out var compileFailure, out var artifact))
        {
            return compileFailure;
        }

        session.Progress(
            new RunProgress.MutantsGenerated(
                artifact.Mutants.Count + artifact.SourceOnly.Count,
                artifact.CompileErrorIds.Count,
                artifact.MutateMs,
                artifact.CompileMs
            )
        );
        if (artifact.SchemataFailure is not null)
        {
            var empty = new TargetResult(layout.TargetName, [], new Dictionary<MutantId, MutantVerdict>(), [],
                new TargetTimings(artifact.MutateMs, artifact.CompileMs, 0, 0), [], 0, new Dictionary<MutantId, DetectionRow>(), target.Selection)
            { Subject = target.Subject };
            return Result.Succeeded(await SourceFallback.CompleteAsync(reference, session, target, empty, artifact).ConfigureAwait(false));
        }

        var launch = new WorkerLaunchPlan(
            session.Layout.EvidencePath is { } path
                ? session.Host with { EvidenceDirectory = Path.Combine(session.Layout.ReportsDirectory, path, layout.TargetName) }
                : session.Host,
            target.TestAssemblyPath,
            layout.MutatedDirectory,
            target.TargetAssemblyName,
            layout.TestResultsDirectory
        );
        var fast = await TestAsync(session, layout, target, artifact, launch).ConfigureAwait(false);
        if (fast.IsFailed(out var failure, out var result))
        {
            return failure;
        }

        return Result.Succeeded(await SourceFallback.CompleteAsync(reference, session, target, result, artifact).ConfigureAwait(false));
    }

    /// <summary>baseline 観測から判定確定までの遂行</summary>
    private async Task<Result<TargetResult, PipelineFailure>> TestAsync(
        PipelineSession session,
        TargetLayout layout,
        PreparedTarget target,
        MutatedArtifact artifact,
        WorkerLaunchPlan launch
    )
    {
        session.Clock.StartPhase();
        var observed = await workerRuns
            .ObserveAsync(launch, session.Request.Execution.BaselineConcurrency, session.Cancellation)
            .ConfigureAwait(false);
        if (observed.IsFailed(out var baselineFailure, out var baseline))
        {
            return session.Cancellation.IsCancellationRequested
                ? Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted())
                : baselineFailure;
        }

        var baselineMs = session.Clock.EndPhase();
        session.Progress(
            new RunProgress.BaselineCompleted(
                baselineMs,
                baseline.Tests.Count,
                baseline.Tests.Count(t => !t.BaselinePassed)
            )
        );
        var verdicts = await verifyMutants
            .ExecuteAsync(
                new VerificationRequest(
                    artifact.Mutants,
                    artifact.CompileErrorIds,
                    baseline,
                    launch,
                    session.Request.Execution,
                    session.Request.ReuseEnabled && artifact.SourceOnly.Count == 0 && artifact.CompileErrorIds.Count == 0,
                    artifact.SourceOnly.Count == 0 && artifact.CompileErrorIds.Count == 0 ? target.Identity : null,
                    artifact.MutatedAssemblyPath,
                    layout.SnapshotPath,
                    session.Progress,
                    session.Cancellation
                )
            )
            .ConfigureAwait(false);
        return Result.Succeeded(
            new TargetResult(
                layout.TargetName,
                artifact.Mutants,
                verdicts.Verdicts,
                baseline.Tests,
                new TargetTimings(artifact.MutateMs, artifact.CompileMs, baselineMs, session.Clock.EndPhase()),
                verdicts.Timings,
                verdicts.WorkerRestarts,
                verdicts.Detections,
                target.Selection
            ) { Coverage = baseline.Coverage, Subject = target.Subject }
        );
    }
}
