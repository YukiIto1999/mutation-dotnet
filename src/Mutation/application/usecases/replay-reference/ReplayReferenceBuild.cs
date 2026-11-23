using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>原本からの作業領域の写し直し、変異の適用、build</summary>
    private async Task<Result<ReferenceBuild, ReferenceFailure>> MaterializeAndBuildAsync(
        ReferenceLayout layout,
        ReferenceMutant? mutant,
        TargetProjects projects,
        string evidenceDirectory,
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
            .BuildAsync(projects, evidenceDirectory, timeout, cancellation)
            .ConfigureAwait(false);
    }

}
