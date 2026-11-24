using Mutation.Application;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>binlog 読取による ILocateTargets の adapter</summary>
public sealed class TargetLocations : ILocateTargets
{
    /// <inheritdoc />
    public BuildInspection FromBuild(string binlogPath, string workDirectory, IReadOnlyList<ProjectRefresh>? required = null)
    {
        var build = BinlogCompilations.Read(binlogPath, CompilerCaptures.StoreIn(workDirectory), required);
        return new BuildInspection(projects => TargetLocation.Select(build, projects), build.Refresh, build.CompiledRequired);
    }
}
