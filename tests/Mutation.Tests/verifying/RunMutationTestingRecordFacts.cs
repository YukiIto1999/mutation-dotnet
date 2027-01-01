using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>走行が報告へ書き出す確定結果における相対 path の基準と worker の証跡の置き場の検査</summary>
public sealed class RunMutationTestingRecordFacts
{
    /// <summary>報告内の相対 path の基準は並べた順によらず全対象 project を含む最も深い directory であり共有する directory が root だけなら root であること</summary>
    /// <param name="first">先に並べた対象 project の path</param>
    /// <param name="second">後に並べた対象 project の path</param>
    /// <param name="root">報告の書き出しが受ける基準の directory</param>
    [Test]
    [Arguments("/repo/A/Sub/S/S.csproj", "/repo/A/A.csproj", "/repo/A")]
    [Arguments("/repo/A/A.csproj", "/repo/A/Sub/S/S.csproj", "/repo/A")]
    [Arguments("/x/A/A.csproj", "/y/B/B.csproj", "/")]
    public async Task The_report_root_is_the_deepest_directory_holding_every_target(
        string first,
        string second,
        string root
    )
    {
        string[] projects = [first, second];
        var pipeline = new FakePipeline([
            .. projects.Select(project => Path.GetFileNameWithoutExtension(project)),
        ]);
        var request = pipeline.Request() with
        {
            Targets =
            [
                .. projects.Select(project => new TargetProjects(
                    project,
                    project.Replace(".csproj", ".Tests.csproj"),
                    "Debug"
                )),
            ],
        };

        var run = await pipeline.Workflow.ExecuteAsync(request, _ => { }, CancellationToken.None);

        await Assert.That(run.IsFailed(out _, out _)).IsFalse();
        await Assert.That(pipeline.Written.Single().ProjectRoot).IsEqualTo(root);
    }

    /// <summary>証跡を求めた走行だけが報告から辿る証跡の path を結果に記し worker に報告の置き場の下にある対象ごとの証跡の置き場を渡すこと</summary>
    /// <param name="recordEvidence">worker の証跡を残す指定</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Only_an_evidence_run_points_the_report_and_the_workers_at_the_evidence(
        bool recordEvidence
    )
    {
        var pipeline = new FakePipeline("A");

        var run = await pipeline.Workflow.ExecuteAsync(
            pipeline.Request() with
            {
                RecordEvidence = recordEvidence,
            },
            _ => { },
            CancellationToken.None
        );

        await Assert.That(run.IsFailed(out _, out var result)).IsFalse();
        var path = result!.EvidencePath;
        await Assert
            .That(path?.StartsWith("evidence/", StringComparison.Ordinal) ?? false)
            .IsEqualTo(recordEvidence);
        string? expected = path is null ? null : Path.Combine("/out", "reports", path, "A");
        await Assert
            .That(pipeline.Launches.Select(launch => launch.Host.EvidenceDirectory).Distinct())
            .IsEquivalentTo([expected]);
        await Assert.That(pipeline.Written.Single().Result.EvidencePath).IsEqualTo(path);
    }
}
