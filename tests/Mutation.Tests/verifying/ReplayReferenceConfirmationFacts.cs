using Mutation.Application;
using TUnit.Assertions.Enums;
using static Mutation.Tests.SourceFallbackHarness;

namespace Mutation.Tests;

/// <summary>source の行に帰属できない変異の build の失敗を、無変異の build を挟んだやり直しで変異に帰属させることの検査</summary>
public sealed class ReplayReferenceConfirmationFacts
{
    /// <summary>無変異の build が通り変異の build がまた失敗したら compile error とし、三つの build の根拠を別々に残すこと</summary>
    /// <param name="stage">変異の build の失敗の段階</param>
    [Test]
    [Arguments(IReferenceBuilds.InfrastructureStage)]
    [Arguments(IReferenceBuilds.InfrastructureTimeoutStage)]
    public async Task A_failure_reproduced_around_a_passing_control_is_a_compile_error(string stage)
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        scene.BuildFailures["k1"] = new(stage, "AD0001 CSC(0)");

        var judged = await ReplayReferenceFacts.Judged(scene, scene.Request("k1"));

        await Assert
            .That(ReplayReferenceFacts.Describe(judged.Verdict))
            .StartsWith("CompileError:")
            .And.Contains("AD0001 CSC(0)");
        await Assert
            .That(judged.Observation.MutantBuildFailure!.Stage)
            .IsEqualTo(IReferenceBuilds.ReproducedStage);
        await Assert
            .That(scene.Builds.Select(build => (build.Built, Path.GetFileName(build.Evidence))))
            .IsEquivalentTo(
                [
                    (ReferenceScene.Original, "baseline"),
                    ("k1", "mutant"),
                    (ReferenceScene.Original, "control"),
                    ("k1", "mutant-retry"),
                ],
                CollectionOrdering.Matching
            );
    }

    /// <summary>やり直した build が通れば、最初の失敗を変異に帰属させず、その build のテストから判定すること</summary>
    [Test]
    public async Task A_failure_that_does_not_recur_is_judged_from_the_retried_build()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        scene.BuildFailures["k1"] = new(IReferenceBuilds.InfrastructureStage, "MSB6006");
        scene.OnBuilt = built => scene.BuildFailures.Remove(built);
        scene.Outcomes["k1"] = ReferenceScene.Failing(ReferenceScene.TestId);

        var judged = await ReplayReferenceFacts.Judged(scene, scene.Request("k1"));

        await Assert
            .That(ReplayReferenceFacts.Describe(judged.Verdict))
            .IsEqualTo($"Killed:{ReferenceScene.TestId}");
        await Assert.That(judged.Observation.MutantBuildFailure).IsNull();
    }

    /// <summary>無変異の build も失敗したら未判定とし、変異の build をやり直さず、両方の理由を残すこと</summary>
    [Test]
    public async Task A_failing_control_leaves_the_mutant_unjudged()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        scene.BuildFailures["k1"] = new(IReferenceBuilds.InfrastructureStage, "CS0006");
        scene.OnBuilt = built =>
        {
            if (built == "k1")
            {
                scene.BuildFailures[ReferenceScene.Original] = new(
                    IReferenceBuilds.InfrastructureStage,
                    "MSB3021"
                );
            }
        };

        var judged = await ReplayReferenceFacts.Judged(scene, scene.Request("k1"));

        await Assert
            .That(ReplayReferenceFacts.Describe(judged.Verdict))
            .IsEqualTo("Unjudged:mutant-build-infrastructure");
        await Assert
            .That(judged.Observation.MutantBuildFailure!.Detail)
            .Contains("CS0006")
            .And.Contains("MSB3021");
        await Assert.That(scene.Builds.Count(build => build.Built == "k1")).IsEqualTo(1);
    }

    /// <summary>やり直しが別の段階で終わったら、その段階の判定にすること</summary>
    /// <param name="stage">やり直した build の失敗の段階</param>
    /// <param name="verdict">期待する判定</param>
    [Test]
    [Arguments(IReferenceBuilds.BuildStage, "CompileError:CS0029")]
    [Arguments("cancelled", "Unjudged:mutant-cancelled")]
    public async Task A_retry_ending_at_another_stage_keeps_that_stage(string stage, string verdict)
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        scene.BuildFailures["k1"] = new(IReferenceBuilds.InfrastructureStage, "MSB6006");
        scene.OnBuilt = built =>
        {
            if (built == "k1")
            {
                scene.BuildFailures["k1"] = new(stage, "CS0029");
            }
        };

        var judged = await ReplayReferenceFacts.Judged(scene, scene.Request("k1"));

        await Assert.That(ReplayReferenceFacts.Describe(judged.Verdict)).IsEqualTo(verdict);
    }

    /// <summary>候補群でも、書き戻した作業領域の無変異の build を挟んで確かめ、残りの変異の判定を続けること</summary>
    [Test]
    public async Task A_cohort_member_is_confirmed_in_the_shared_workspace()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2")];
        scene.BuildFailures["k1"] = new(IReferenceBuilds.InfrastructureStage, "AD0001 CSC(0)");

        var result = await JudgeAll(scene, Member(1, "k1"), Member(2, "k2"));

        var verdicts = Verdicts(result).ToList();
        await Assert.That(verdicts[0]).StartsWith("CompileError:");
        await Assert.That(verdicts[1]).IsEqualTo("Survived");
        await Assert
            .That(scene.Builds.Select(build => build.Built))
            .IsEquivalentTo(
                [ReferenceScene.Original, "k1", ReferenceScene.Original, "k1", "k2"],
                CollectionOrdering.Matching
            );
    }
}
