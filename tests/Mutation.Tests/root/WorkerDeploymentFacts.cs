using System.Text.Json;
using Mutation.Infrastructure.Workers;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>CLI と同じ MutationWorkerPayload.targets で test の出力に置いた worker/ について既定の起動経路と依存の分離を確かめる検査</summary>
public sealed class WorkerDeploymentFacts
{
    /// <summary>test の出力の worker の配置 directory</summary>
    private static string WorkerDirectory =>
        Path.Combine(AppContext.BaseDirectory, DefaultWorkerHost.DirectoryName);

    /// <summary>既定の host が明示の path なしで出力の worker/ にある worker assembly を開くこと</summary>
    [Test]
    public async Task Default_host_opens_the_worker_assembly_in_the_isolated_directory()
    {
        var host = DefaultWorkerHost.Resolve();

        await Assert
            .That(host.DllPath)
            .IsEqualTo(Path.Combine(WorkerDirectory, "Mutation.Worker.dll"));
        await Assert.That(File.Exists(host.DllPath)).IsTrue();
    }

    /// <summary>worker/ が自分の deps と runtimeconfig で依存を解き engine の依存も doc の xml も apphost も持たないこと</summary>
    [Test]
    public async Task Isolated_directory_carries_only_the_worker_runtime()
    {
        using var deps = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(WorkerDirectory, "Mutation.Worker.deps.json"))
        );
        var libraries = deps
            .RootElement.GetProperty("libraries")
            .EnumerateObject()
            .Select(library => library.Name.Split('/')[0])
            .ToArray();
        var files = Directory
            .EnumerateFiles(WorkerDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(WorkerDirectory, path))
            .ToArray();

        await Assert
            .That(File.Exists(Path.Combine(WorkerDirectory, "Mutation.Worker.runtimeconfig.json")))
            .IsTrue();
        await Assert.That(libraries).Contains("Mutation.Worker");
        await Assert.That(libraries).Contains("xunit.runner.utility");
        await Assert
            .That(
                libraries
                    .Intersect([
                        "Mutation",
                        "Microsoft.CodeAnalysis.CSharp",
                        "MSBuild.StructuredLogger",
                    ])
                    .ToArray()
            )
            .IsEmpty();
        await Assert.That(files).Contains("xunit.runner.utility.netcoreapp10.dll");
        await Assert
            .That(
                files
                    .Intersect([
                        "Mutation.dll",
                        "Microsoft.CodeAnalysis.dll",
                        "Mutation.Worker.xml",
                        "Mutation.Worker",
                    ])
                    .ToArray()
            )
            .IsEmpty();
    }
}
