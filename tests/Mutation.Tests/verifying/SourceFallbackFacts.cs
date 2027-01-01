using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>単体検査の子 process 一つに与える期限の検査</summary>
public sealed class SourceFallbackFacts
{
    /// <summary>子 process 一つの期限は 10 分とこの走行の build の所要時間を 3 倍した値のうち大きい方であること</summary>
    /// <param name="buildSeconds">この走行の build の所要秒数</param>
    /// <param name="timeoutSeconds">期限の秒数</param>
    [Test]
    [Arguments(0, 600)]
    [Arguments(300, 900)]
    public async Task A_child_process_gets_the_longer_of_ten_minutes_and_three_builds(
        int buildSeconds,
        int timeoutSeconds
    )
    {
        var output = Path.Combine(Path.GetTempPath(), "source-fallback-timeout");
        var projects = new TargetProjects(
            Path.Combine(output, "Target.csproj"),
            Path.Combine(output, "Tests.csproj"),
            "Debug"
        );
        var request = new RunRequest(
            [projects],
            new MutationSelection([], null, false, [], []),
            new ExecutionSettings(1, false, false, false),
            output,
            false
        );
        var session = new PipelineSession(
            request,
            new RunLayout(output, request.Selection),
            new WorkerHost("dotnet", "worker.dll"),
            _ => { },
            CancellationToken.None
        )
        {
            BuildElapsed = TimeSpan.FromSeconds(buildSeconds),
        };

        await Assert
            .That(SourceFallback.Timeout(session))
            .IsEqualTo(TimeSpan.FromSeconds(timeoutSeconds));
    }
}
