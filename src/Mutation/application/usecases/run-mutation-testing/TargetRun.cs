using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>対象一件について継承の照合から判定確定までの遂行</summary>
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

    /// <summary>継承の照合・変異生成・baseline 観測・判定確定の遂行</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="name">置き場と報告で対象を指す名前</param>
    /// <returns>成功なら対象の確定結果(失敗なら中断理由)</returns>
    public async Task<Result<TargetResult, PipelineFailure>> ExecuteAsync(
        PipelineSession session,
        PreparedTarget target,
        string name
    )
    {
        var layout = session.Layout.For(name);
        if (target.Unbuilt is { } unbuilt)
        {
            // 保存を読みも書きもせずに前回の判定を次に build する走行の継承用に保持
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
            // 報告は source を読み直して書くので保存と照らした内容が今も同じことを確認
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
            // 走行の間に消えた入力の失敗で走行の全体を落とさずこの対象の失敗として残りの対象へ進む処理
            return Result.Failed<PipelineFailure>(Replaced(target, InputScope.Everything)!);
        }
    }

    /// <summary>準備の後に対象の入力の内容が置き換わった失敗(置き換わっていなければ不在)</summary>
    /// <remarks>判定が始まる前の段では部分的に残せる結果を持たないので対象の失敗として処理</remarks>
    /// <param name="target">準備済みの対象</param>
    /// <param name="scope">確かめる入力の範囲</param>
    private static PipelineFailure.InputsChanged? Replaced(
        PreparedTarget target,
        InputScope scope
    ) =>
        target.Inputs.Changed(scope) is { Count: > 0 } paths
            ? new PipelineFailure.InputsChanged(paths)
            : null;

    /// <summary>保存と生成入力が完全一致したときの前回結果の再利用(一致しなければ不在)</summary>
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
        // 判定する変異が一件もない対象では基準実行の観測を使う判定がないので test の省略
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

        var launch = LaunchPlan(session, layout, target, artifact);
        var deployed = await DeployedOriginalAsync(session, layout, target, artifact, launch)
            .ConfigureAwait(false);
        return deployed.HasValue
            ? deployed.Value
            : await TestAsync(session, layout, target, artifact, launch).ConfigureAwait(false);
    }

    /// <summary>
    /// 変異を織り込んだ成果物で worker を起動する情報
    /// 証跡の置き場があれば対象ごとの証跡先を起動情報に添付
    /// </summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="layout">対象名に対応する保存先</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="artifact">変異の生成成果</param>
    /// <returns>baseline 観測と変異実行に共通する起動情報</returns>
    private static WorkerLaunchPlan LaunchPlan(
        PipelineSession session,
        TargetLayout layout,
        PreparedTarget target,
        MutatedArtifact artifact
    ) =>
        new(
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
}
