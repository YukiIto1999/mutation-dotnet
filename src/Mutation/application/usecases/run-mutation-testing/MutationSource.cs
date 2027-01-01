using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>一回の変異検査で使う対象の準備・同一性の算出・変異の生成</summary>
/// <param name="prepareTarget">対象の準備</param>
/// <param name="generateMutants">変異の生成</param>
/// <param name="fingerprints">再利用の同一性の計算</param>
/// <param name="evaluations">build の前に対象を外す判定に使う project の評価</param>
public sealed partial class MutationSource(
    PrepareTarget prepareTarget,
    GenerateMutants generateMutants,
    IFingerprints fingerprints,
    IProjectEvaluations evaluations
) : IMutantSource
{
    /// <inheritdoc />
    public async Task<
        Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure>
    > PrepareAsync(
        IReadOnlyList<TargetProjects> targets,
        RunLayout layout,
        ExecutionSettings execution,
        WorkerHost host,
        CancellationToken cancellation = default
    )
    {
        var selection = layout.Selection;
        var unbuilt = await UnbuiltAsync(targets, selection, cancellation).ConfigureAwait(false);
        TargetProjects[] kept = [.. targets.Where((_, index) => !unbuilt[index].HasValue)];
        IReadOnlyList<Result<PreparedProject, PipelineFailure>> projectResults = [];
        if (kept.Length > 0)
        {
            var located = await prepareTarget
                .ExecuteAsync(kept, layout.WorkDirectory, cancellation)
                .ConfigureAwait(false);
            if (located.IsFailed(out var failure, out var builtResults))
            {
                return failure;
            }

            projectResults = builtResults;
        }

        var run = fingerprints.Capture(
            new ReuseSettings(
                selection,
                execution.ValidateSurvivors,
                execution.ExcludeStatic,
                execution.Policy
            )
            {
                OmittedIgnored = execution.OmittedIgnored.Patterns,
                ExcludedTestTraits = execution.ExcludedTestTraits.Patterns,
            },
            layout.WorkDirectory,
            host
        );
        var results = new List<Result<PreparedTarget, PipelineFailure>>(targets.Count);
        var built = 0;
        for (var index = 0; index < targets.Count; index++)
        {
            results.Add(
                unbuilt[index].HasValue
                    ? unbuilt[index].GetValueOrDefault()
                    : Describe(targets[index], projectResults[built++], selection, run, execution)
            );
        }

        return Result.Succeeded<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>>(results);
    }

    /// <summary>対象一件の差分と候補の範囲の解決・同一性の算出・生成入力を保持した準備結果の作成</summary>
    /// <param name="target">元の対象指定</param>
    /// <param name="project">build で特定した project の情報か特定できなかった理由</param>
    /// <param name="selection">変異候補を選ぶ指定</param>
    /// <param name="run">走行で共通の入力指紋の部分と確かめられなかった入力のどちらか</param>
    /// <param name="execution">実行時の被覆の用途を決める設定</param>
    /// <returns>変異生成に進める対象の情報か準備できなかった理由</returns>
    private Result<PreparedTarget, PipelineFailure> Describe(
        TargetProjects target,
        Result<PreparedProject, PipelineFailure> project,
        MutationSelection selection,
        Result<RunClosure, UnverifiedInput> run,
        ExecutionSettings execution
    )
    {
        if (project.IsFailed(out var projectFailure, out var value))
        {
            return projectFailure;
        }

        // build の間に編集された行も差分に入るよう build の前の解決を使い回さずに行う解き直し
        var resolved = generateMutants.ResolveChanges(selection, target.ProjectPath);
        if (resolved.IsFailed(out var changeFailure, out var changes))
        {
            return changeFailure;
        }

        var impact = GenerateMutants.Assess(changes, value.Graph, selection);
        var inputs = fingerprints.Observe(
            run,
            value.Sut,
            value.Graph,
            value.TestAssembly,
            changes,
            impact?.Key ?? ""
        );
        return Result.Succeeded<PreparedTarget>(
            new PreparedMutation(
                target,
                value.TestAssembly,
                Path.GetFileNameWithoutExtension(value.Sut.OutputPath),
                inputs.Identity,
                impact?.Selection,
                generateMutants,
                value.Sut,
                selection,
                changes,
                impact,
                execution is { Mode: VerificationMode.Strict, DetectionMatrix: true }
                    && value.TestRunner == NativeRunner.TestingPlatformApplication
            )
            {
                Subject = value.Sut,
                TestRunner = value.TestRunner,
                SubjectBinlog = value.BinlogPath,
                Inputs = inputs.Watch,
                ReferencedProjects =
                [
                    .. value.Graph.Upstream.Select(project => project.ProjectFile),
                    .. value.Graph.UnbuiltProjects,
                ],
            }
        );
    }

    /// <summary>準備した一件だけの入力を保持する変異生成</summary>
    /// <param name="Request">元の対象指定</param>
    /// <param name="TestAssemblyPath">テスト assembly</param>
    /// <param name="TargetAssemblyName">差し替え対象の名前</param>
    /// <param name="Identity">再利用の同一性</param>
    /// <param name="Selection">候補の範囲の記録</param>
    /// <param name="Generator">変異生成の処理</param>
    /// <param name="Sut">対象の csc 呼び出し</param>
    /// <param name="MutationSelection">変異対象の選別</param>
    /// <param name="Changes">解決済みの差分</param>
    /// <param name="Impact">変更の影響から選んだ候補の範囲</param>
    /// <param name="AggregateCoverageOnly">
    /// 全名簿の実行全体に対する到達の観測だけを使う指定
    /// 証明付き共有実行を使わない MTP 実行体の strict の検出行列だけが使う指定
    /// </param>
    private sealed record PreparedMutation(
        TargetProjects Request,
        string TestAssemblyPath,
        string TargetAssemblyName,
        Result<ReuseIdentity, UnverifiedInput> Identity,
        CandidateSelection? Selection,
        GenerateMutants Generator,
        CscInvocation Sut,
        MutationSelection MutationSelection,
        ChangedLines? Changes,
        ImpactAssessment? Impact,
        bool AggregateCoverageOnly
    ) : PreparedTarget(Request, TestAssemblyPath, TargetAssemblyName, Identity, Selection)
    {
        /// <inheritdoc />
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
            string mutatedDirectory,
            CancellationToken cancellation
        ) =>
            Generator.ExecuteAsync(
                Sut,
                MutationSelection,
                Changes,
                Impact,
                AggregateCoverageOnly,
                mutatedDirectory,
                cancellation
            );
    }
}
