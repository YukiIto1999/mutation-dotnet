using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>対象の build の起動の検査</summary>
public sealed class BinlogBuildsFacts
{
    /// <summary>検査の作業 directory をどこに置いても、テスト project の側の global.json が SDK を選ぶこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_test_project_decides_the_sdk()
    {
        var root = Directory.CreateTempSubdirectory("binlog-builds-facts");
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(root.FullName, "global.json"),
                """{ "sdk": { "version": "99.8.700", "rollForward": "disable" } }"""
            );

            var built = await BuildAsync(root.FullName, CancellationToken.None);

            await Assert.That(built.IsFailed(out var failed, out _)).IsTrue();
            await Assert
                .That((failed.Failure as PipelineFailure.BuildFailed)?.Detail)
                .Contains("99.8.700");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>始める前に取り消された build が、失敗でなく中断になること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_cancelled_build_is_an_interruption()
    {
        var root = Directory.CreateTempSubdirectory("binlog-builds-facts");
        try
        {
            var built = await BuildAsync(root.FullName, new CancellationToken(canceled: true));

            await Assert
                .That(
                    built.IsFailed(out var failed, out _)
                        && failed.Failure is PipelineFailure.Interrupted
                )
                .IsTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>root に置いた project の build</summary>
    private static Task<Result<string, PipelineFailure>> BuildAsync(
        string root,
        CancellationToken cancellation
    ) =>
        new BinlogBuilds().BuildAsync(
            [
                new TargetProjects(
                    Path.Combine(root, "Target.csproj"),
                    Path.Combine(root, "Tests.csproj"),
                    "Debug"
                ),
            ],
            Path.Combine(root, "work"),
            cancellation
        );
}
