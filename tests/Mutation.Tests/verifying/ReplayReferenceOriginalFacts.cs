using Mutation.Application;
using static Mutation.Tests.ReplayReferenceFacts;

namespace Mutation.Tests;

/// <summary>単独の reference が元の build の失敗と元のテストの後の取り消しで、変異の build に進まないことの検査</summary>
public sealed class ReplayReferenceOriginalFacts
{
    /// <summary>元の build の失敗は、取り消しでなければ複写しなかった無視対象を案内すること</summary>
    [Test]
    [Arguments(false, true, true)]
    [Arguments(false, false, false)]
    [Arguments(true, true, false)]
    public async Task An_original_build_failure_points_at_omitted_ignored_files_unless_cancelled(
        bool cancelled,
        bool ignored,
        bool hinted
    )
    {
        var scene = new ReferenceScene();
        scene.BuildFailures[ReferenceScene.Original] = new(IReferenceBuilds.BuildStage, "MSB3030");
        scene.IgnoredPaths = ignored
            ? [Path.Combine(scene.Root, "src", "secrets", "local.json")]
            : [];

        var failure = await Failure(scene, scene.Request(null), new CancellationToken(cancelled));

        await Assert
            .That(failure.Stage)
            .IsEqualTo(cancelled ? "cancelled" : IReferenceBuilds.BuildStage);
        await Assert
            .That(
                failure.Detail.Contains(
                    $"'{Path.Combine("secrets", "local.json")}'",
                    StringComparison.Ordinal
                )
            )
            .IsEqualTo(hinted);
        await Assert.That(scene.Builds.Count).IsEqualTo(cancelled ? 0 : 1);
    }

    /// <summary>元のテストの後に取り消された変異は、build せずに未判定にすること</summary>
    [Test]
    public async Task Cancellation_after_the_original_tests_leaves_the_mutant_unbuilt_and_unjudged()
    {
        using var cancellation = new CancellationTokenSource();
        var scene = new ReferenceScene { OnRun = _ => cancellation.Cancel() };
        scene.Candidates = [scene.Candidate("k1")];

        var judged = await Judged(scene, scene.Request("k1"), cancellation.Token);

        await Assert.That(Describe(judged.Verdict)).IsEqualTo("Unjudged:mutant-cancelled");
        await Assert
            .That(scene.Builds.Select(build => build.Built))
            .IsEquivalentTo([ReferenceScene.Original]);
    }
}
