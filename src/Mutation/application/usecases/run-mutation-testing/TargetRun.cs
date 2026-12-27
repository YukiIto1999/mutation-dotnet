using System.Diagnostics;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>対象一件の、継承の照合から判定確定までの遂行</summary>
/// <param name="workerRuns">worker 実行の port</param>
/// <param name="snapshots">保存と継承の port</param>
/// <param name="reference">元の source と単体変異を再ビルドして検査する経路</param>
internal sealed partial class TargetRun(
    IWorkerRuns workerRuns,
    ISnapshots snapshots,
    ReplayReference? reference
)
{
    /// <summary>一括で織り込んだ変異の実行</summary>
    private readonly VerifyMutants verify = new(workerRuns);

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
                )
                {
                    Unbuilt = unbuilt,
                }
            );
        }

        if (session.Request.ReuseEnabled && TryRebuild(session, layout, target) is { } reused)
        {
            // 報告は source を読み直して書くので、保存と照らした内容が今も同じことを確かめる
            return Replaced(target, InputScope.Everything) is { } replaced
                ? Result.Failed<PipelineFailure>(replaced)
                : Result.Succeeded(
                    reused with
                    {
                        Selection = target.Selection,
                        Subject = target.Subject,
                    }
                );
        }

        try
        {
            return await MutateAndTestAsync(session, layout, target).ConfigureAwait(false);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException
                && Replaced(target, InputScope.Everything) is not null
            )
        {
            // 走行の間に消えた入力の失敗で走行の全体を落とさず、この対象の失敗として残りの対象へ進む
            return Result.Failed<PipelineFailure>(Replaced(target, InputScope.Everything)!);
        }
    }

    /// <summary>準備の後に、対象の入力の内容が置き換わった失敗。置き換わっていなければ不在</summary>
    /// <remarks>判定が始まる前の段は、部分的に残せる結果を持たないので、対象の失敗にする</remarks>
    /// <param name="target">準備済みの対象</param>
    /// <param name="scope">確かめる入力の範囲</param>
    private static PipelineFailure.InputsChanged? Replaced(
        PreparedTarget target,
        InputScope scope
    ) =>
        target.Inputs.Changed(scope) is { Count: > 0 } paths
            ? new PipelineFailure.InputsChanged(paths)
            : null;

    /// <summary>保存と生成入力が完全一致したときの、前回結果の再利用。一致しなければ不在</summary>
    private TargetResult? TryRebuild(
        PipelineSession session,
        TargetLayout layout,
        PreparedTarget target
    )
    {
        var rebuilt = snapshots.TryRebuild(layout.SnapshotPath, target.Identity, layout.TargetName);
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

        var compiled = await target
            .GenerateAsync(layout.MutatedDirectory, session.Cancellation)
            .ConfigureAwait(false);
        if (
            !session.Cancellation.IsCancellationRequested
            && Replaced(target, InputScope.Everything) is { } regenerated
        )
        {
            return Result.Failed<PipelineFailure>(regenerated);
        }

        if (compiled.IsFailed(out var compileFailure, out var artifact))
        {
            return compileFailure;
        }

        session.Progress(
            new RunProgress.MutantsGenerated(
                artifact.Mutants.Count + artifact.SourceOnly.Count,
                artifact.CompileErrorIds.Count,
                artifact.MutateMs,
                artifact.CompileMs,
                artifact.SchemataFailure
            )
        );
        // 判定する変異が一件もない対象では、基準実行の観測を使う判定がないので test を流さない
        if (artifact.Mutants.Count == 0 && artifact.SourceOnly.Count == 0)
        {
            return Result.Succeeded(
                await JudgeAsync(
                        new Judging(
                            session,
                            layout,
                            target,
                            artifact,
                            BaselineProfile.None,
                            Launch: null
                        )
                    )
                    .ConfigureAwait(false)
            );
        }

        var launch = new WorkerLaunchPlan(
            session.Layout.EvidencePath is { } path
                ? session.Host with
                {
                    EvidenceDirectory = Path.Combine(
                        session.Layout.ReportsDirectory,
                        path,
                        layout.TargetName
                    ),
                }
                : session.Host,
            target.TestAssemblyPath,
            layout.MutatedDirectory,
            target.TargetAssemblyName,
            layout.TestResultsDirectory,
            artifact.Assembly?.SwitchAddress
        )
        {
            TestRunner = target.TestRunner,
            Strict = session.Request.Execution.Mode == VerificationMode.Strict,
            ExcludedTraits = session.Request.Execution.ExcludedTestTraits,
        };
        var deployed = await DeployedOriginalAsync(session, layout, target, artifact, launch)
            .ConfigureAwait(false);
        return deployed.HasValue
            ? deployed.Value
            : await TestAsync(session, layout, target, artifact, launch).ConfigureAwait(false);
    }

    /// <summary>baseline 観測から判定確定までの遂行</summary>
    /// <remarks>元のテストが全件成功しなければ、変異のもとでの失敗を元からの失敗と見分けられないので、どの変異も検査せず対象の失敗にする</remarks>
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
