using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>対象一件の、継承の照合から判定確定までの遂行</summary>
/// <param name="verifyMutants">対象の変異の判定と保存</param>
/// <param name="workerRuns">worker 実行の port</param>
/// <param name="snapshots">保存と継承の port</param>
/// <param name="reference">元の source と単体変異を再ビルドして検査する経路</param>
internal sealed partial class TargetRun(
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
        if (target.Unbuilt is { } unbuilt)
        {
            // 保存を読みも書きもせず、前回の判定を次に build する走行の継承へ残す
            return Result.Succeeded(
                new TargetResult(
                    layout.TargetName,
                    [],
                    new Dictionary<MutantId, MutantVerdict>(),
                    [],
                    TargetTimings.None,
                    [],
                    0,
                    new Dictionary<MutantId, DetectionRow>(),
                    target.Selection
                ) { Unbuilt = unbuilt }
            );
        }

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

        var compiled = await target.GenerateAsync(layout.MutatedDirectory, session.Cancellation).ConfigureAwait(false);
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
        // 判定する変異が一件もない対象では、基準実行の観測を使う判定がないので test を流さない
        if (artifact.Mutants.Count == 0 && artifact.SourceOnly.Count == 0)
        {
            return Result.Succeeded(await WithoutBaselineAsync(session, layout, target, artifact, 0, null).ConfigureAwait(false));
        }

        var launch = new WorkerLaunchPlan(
            session.Layout.EvidencePath is { } path
                ? session.Host with { EvidenceDirectory = Path.Combine(session.Layout.ReportsDirectory, path, layout.TargetName) }
                : session.Host,
            target.TestAssemblyPath,
            layout.MutatedDirectory,
            target.TargetAssemblyName,
            layout.TestResultsDirectory
        )
        {
            TestRunner = target.TestRunner,
            Strict = session.Request.Execution.Mode == VerificationMode.Strict,
            ExcludedTraits = session.Request.Execution.ExcludedTestTraits,
            Original = artifact.MutatedAssemblyPath is null,
        };
        var deployed = await DeployedOriginalAsync(session, layout, target, artifact, launch).ConfigureAwait(false);
        if (deployed.HasValue)
        {
            return deployed.Value;
        }

        if (artifact.SchemataFailure is not null)
        {
            return Result.Succeeded(
                await WithoutBaselineAsync(session, layout, target, artifact, 0, null).ConfigureAwait(false)
            );
        }
        return await TestAsync(session, layout, target, artifact, launch).ConfigureAwait(false);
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
            .ObserveAsync(
                launch,
                session.Request.Execution.BaselineConcurrency,
                session.Request.Execution.Mode,
                !session.Request.Execution.DetectionMatrix,
                session.Cancellation
            )
            .ConfigureAwait(false);
        if (observed.IsFailed(out var baselineFailure, out var baseline))
        {
            if (session.Cancellation.IsCancellationRequested || baselineFailure.Failure is PipelineFailure.Interrupted)
            {
                return Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted());
            }

            return artifact.RequiresSourceReplay
                ? Result.Succeeded(await WithoutBaselineAsync(session, layout, target, artifact, session.Clock.EndPhase(), baselineFailure.Failure)
                    .ConfigureAwait(false))
                : baselineFailure;
        }

        return await VerifyObservedAsync(session, layout, target, artifact, launch, baseline).ConfigureAwait(false);
    }

    /// <summary>元の名簿と、生成した assembly がある場合の不活性対照に基づく対象の判定</summary>
    private async Task<Result<TargetResult, PipelineFailure>> VerifyObservedAsync(
        PipelineSession session, TargetLayout layout, PreparedTarget target, MutatedArtifact artifact, WorkerLaunchPlan launch, BaselineProfile baseline)
    {
        var hasSourceFallback = artifact.RequiresSourceReplay;
        var baselineMs = session.Clock.EndPhase();
        session.Progress(
            new RunProgress.BaselineCompleted(
                baselineMs,
                baseline.Tests.Count,
                baseline.Tests.Count(t => !t.BaselinePassed),
                baseline.WalkAbsence
            ) { ExcludedByTrait = baseline.ExcludedTests }
        );
        if (artifact.MutatedAssemblyPath is not { } mutatedPath)
        {
            return Result.Succeeded(await WithoutBaselineAsync(session, layout, target, artifact, baselineMs, null, baseline)
                .ConfigureAwait(false));
        }

        var verdicts = await verifyMutants
            .ExecuteAsync(
                new VerificationRequest(
                    artifact.Mutants,
                    artifact.CompileErrorIds,
                    baseline,
                    launch,
                    session.Request.Execution,
                    session.Request.InheritanceRequested && !hasSourceFallback,
                    hasSourceFallback ? null : target.Identity,
                    mutatedPath,
                    layout.SnapshotPath,
                    session.Progress,
                    session.Cancellation
                ) { DeferSnapshot = hasSourceFallback }
            )
            .ConfigureAwait(false);
        var fast = new TargetResult(
            layout.TargetName,
            artifact.Mutants,
            verdicts.Verdicts,
            baseline.Tests,
            new TargetTimings(artifact.MutateMs, artifact.CompileMs, baselineMs, session.Clock.EndPhase()),
            verdicts.Timings,
            verdicts.WorkerRestarts,
            verdicts.Detections,
            target.Selection
        ) { Coverage = baseline.Coverage, Subject = target.Subject };
        return Result.Succeeded(
            hasSourceFallback
                ? await CompleteSourceAsync(session, layout, target, artifact, fast, baseline).ConfigureAwait(false)
                : fast
        );
    }

}
