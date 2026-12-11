using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>dotnet build による IBinlogBuilds の adapter</summary>
public sealed class BinlogBuilds : IBinlogBuilds
{
    /// <inheritdoc />
    public Task<Result<string, PipelineFailure>> BuildAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory,
        CancellationToken cancellation
    ) =>
        BuildExecution.BuildSelectedAsync(projects, workDirectory, forceRebuild: false, cancellation);

    /// <inheritdoc />
    public Task<Result<string, PipelineFailure>> RefreshAsync(
        IReadOnlyList<TargetProjects> projects, string workDirectory, IReadOnlyList<ProjectRefresh> refresh, CancellationToken cancellation
    ) =>
        BuildExecution.BuildSelectedAsync(projects, workDirectory, forceRebuild: false, cancellation, refresh);

    /// <inheritdoc />
    public Task<Result<string, PipelineFailure>> RebuildAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory,
        CancellationToken cancellation
    ) =>
        BuildExecution.BuildSelectedAsync(projects, workDirectory, forceRebuild: true, cancellation);
}
