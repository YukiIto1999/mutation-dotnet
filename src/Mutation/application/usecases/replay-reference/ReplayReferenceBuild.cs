using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>複写しなかった無視対象が元の build の失敗の原因でありうる場合の案内</summary>
    /// <param name="layout">複写から除いた無視対象を持つ配置</param>
    /// <param name="failure">元の build の失敗</param>
    /// <returns>複写しなかった無視対象があれば、その案内を添えた元の build の失敗</returns>
    private static ReferenceFailure OriginalBuildFailure(
        ReferenceLayout layout,
        ReferenceFailure failure
    )
    {
        if (layout.IgnoredPaths.Count == 0 || failure.Stage == "cancelled")
        {
            return failure;
        }

        var first = Path.GetRelativePath(layout.Base, layout.IgnoredPaths[0]);
        return failure with
        {
            Detail =
                $"{failure.Detail}{Environment.NewLine}隔離した作業領域は Git の無視対象 ('{first}' など) を含まない。build が読む file が無視対象にあれば、秘密でないものを Git の無視対象から外す",
        };
    }

    /// <summary>原本を写した作業領域での build と、複写しなかった無視対象に入力でありうるものが無いことの確認</summary>
    private async Task<Result<ReferenceBuild, ReferenceFailure>> BuildOriginalAsync(
        ReferenceRequest request,
        ReferenceLayout layout,
        TargetProjects projects,
        CancellationToken cancellation
    )
    {
        var built = await MaterializeAndBuildAsync(
                layout,
                null,
                projects,
                BuildEvidence(request, "baseline"),
                null,
                request.Timeout,
                cancellation
            )
            .ConfigureAwait(false);
        if (built.IsFailed(out var failed, out var baseline))
        {
            return Result.Failed(OriginalBuildFailure(layout, failed.Failure));
        }

        return workspaces.CheckIgnoredInputs(layout, baseline.BinlogPath) is { } problem
            ? Result.Failed(problem)
            : built;
    }

    /// <summary>原本からの作業領域の写し直し、変異の適用、build</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="mutant">適用する候補。無変異の build では不在</param>
    /// <param name="projects">作業領域での対象とテストの project</param>
    /// <param name="evidenceDirectory">binlog を置く directory</param>
    /// <param name="control">同じ配置で成功した無変異の build の binlog。無変異の build では不在</param>
    /// <param name="timeout">子 process 一つの期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>build の成果か、段階の名前付きの失敗</returns>
    private async Task<Result<ReferenceBuild, ReferenceFailure>> MaterializeAndBuildAsync(
        ReferenceLayout layout,
        ReferenceMutant? mutant,
        TargetProjects projects,
        string evidenceDirectory,
        string? control,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        if (cancellation.IsCancellationRequested)
        {
            return Result.Failed(new ReferenceFailure("cancelled", "取り消しを受けて止めた"));
        }

        var materialized = workspaces.Materialize(layout);
        if (mutant is not null && !materialized.IsFailed(out _, out var fresh))
        {
            materialized = workspaces.Apply(fresh, mutant);
        }

        if (materialized.IsFailed(out var failed, out _))
        {
            return failed;
        }

        return await builds
            .BuildAsync(projects, evidenceDirectory, control, timeout, cancellation)
            .ConfigureAwait(false);
    }
}
