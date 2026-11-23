using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>binlog 読取による ILocateTargets の adapter</summary>
public sealed class TargetLocations : ILocateTargets
{
    /// <inheritdoc />
    public Func<TargetProjects, Result<LocatedTarget, PipelineFailure>> FromBuild(string binlogPath, string workDirectory)
    {
        var build = BinlogCompilations.Read(binlogPath, CompilerCaptures.StoreIn(workDirectory));
        return projects => TargetLocation.Select(build, projects);
    }
}
