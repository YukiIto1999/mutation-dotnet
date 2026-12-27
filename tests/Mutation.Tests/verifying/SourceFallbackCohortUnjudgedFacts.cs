using Mutation.Application;
using TUnit.Assertions.Enums;
using static Mutation.Tests.SourceFallbackHarness;

namespace Mutation.Tests;

/// <summary>単体ソース候補のうち、選べない、取り消された、共有の基準が崩れた、または観測が欠けた変異だけが未判定になることの検査</summary>
public sealed class SourceFallbackCohortUnjudgedFacts
{
    /// <summary>作業領域に無い文書、消えた鍵、別の文書の鍵、鍵の無い変異は、その変異だけを未判定にし、列挙は写した文書の和に絞ること</summary>
    [Test]
    public async Task Unselectable_members_are_unjudged_alone()
    {
        var scene = new ReferenceScene();
        scene.Candidates =
        [
            scene.Candidate("k1"),
            scene.Candidate("k4", "Other.cs"),
            scene.Candidate("k6", "Other.cs"),
        ];

        var result = await JudgeAll(
            scene,
            Member(1, "k1"),
            Member(2, "k2", "Generated.cs"),
            Member(3, "k3"),
            Member(4, "k4"),
            Member(5, null),
            Member(6, "k6", "Other.cs")
        );

        await Assert
            .That(Verdicts(result))
            .IsEquivalentTo([
                "Survived",
                $"Unjudged:select: 単体変異の文書を作業領域に複写できていない: {Path.Combine("Target", "Generated.cs")}",
                "Unjudged:select: 鍵 k3 の候補が現在の source に無い",
                "Unjudged:select: 鍵 k4 の候補が現在の source に無い",
                "Unjudged:単体の source でこの変異を再現できない",
                "Survived",
            ]);
        await Assert
            .That(scene.Enumerated.Single().Documents)
            .IsEquivalentTo([
                scene.Layout.ToWorkspace(scene.Document("Rules.cs")),
                scene.Layout.ToWorkspace(scene.Document("Other.cs")),
            ]);
    }

    /// <summary>選べた変異が一件も無ければ元のテストを走らせないこと</summary>
    [Test]
    public async Task No_original_tests_run_when_no_member_can_be_selected()
    {
        var scene = new ReferenceScene();

        var result = await JudgeAll(scene, Member(1, "k1"));

        await Assert
            .That(Verdicts(result))
            .IsEquivalentTo(["Unjudged:select: 鍵 k1 の候補が現在の source に無い"]);
        await Assert.That(scene.Runs).IsEmpty();
    }

    /// <summary>元のテストの最中の取り消しは、その変異を中断とし、残りの変異を実行しないこと</summary>
    [Test]
    public async Task Cancelling_during_the_original_tests_interrupts_the_member_and_skips_the_rest()
    {
        using var cancellation = new CancellationTokenSource();
        var scene = new ReferenceScene
        {
            OnRun = built =>
            {
                if (built == ReferenceScene.Original)
                {
                    cancellation.Cancel();
                }
            },
        };
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2")];
        scene.Outcomes["k1"] = ReferenceScene.Failing(ReferenceScene.TestId);

        var result = await JudgeAsync(
            scene,
            false,
            Roster(1),
            cancellation.Token,
            Member(1, "k1"),
            Member(2, "k2")
        );

        await Assert
            .That(Verdicts(result))
            .IsEquivalentTo(
                ["Unjudged:Interrupted", "Unjudged:NotRun"],
                CollectionOrdering.Matching
            );
    }

    /// <summary>元の build の失敗と元の名簿との不一致は、一度だけ確かめて全変異を build せずに未判定にすること</summary>
    [Test]
    [Arguments("build", "Unjudged:build: MSB3030", 1)]
    [Arguments("roster", "Unjudged:worker-baseline-mismatch: ", 2)]
    public async Task A_shared_original_problem_leaves_every_member_unjudged_once(
        string problem,
        string verdict,
        int observed
    )
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2")];
        if (problem == "build")
        {
            scene.BuildFailures[ReferenceScene.Original] = new(
                IReferenceBuilds.BuildStage,
                "MSB3030"
            );
        }

        var result = await JudgeAsync(
            scene,
            false,
            Roster(observed),
            CancellationToken.None,
            Member(1, "k1"),
            Member(2, "k2")
        );

        foreach (var description in Verdicts(result))
        {
            await Assert.That(description).StartsWith(verdict);
        }
        await Assert
            .That(scene.Builds.Select(build => build.Built))
            .IsEquivalentTo([ReferenceScene.Original]);
        await Assert.That(scene.Removed).IsEqualTo(1);
    }

    /// <summary>書き戻せず写し直しもできなかった変異だけを未判定にすること</summary>
    [Test]
    [Arguments(true, "Unjudged:mutant-restore: 書き戻せない")]
    [Arguments(false, "Survived")]
    public async Task An_unrestorable_workspace_leaves_the_mutant_unjudged(
        bool recopyFails,
        string verdict
    )
    {
        var scene = new ReferenceScene { RestoreFailure = new("restore", "書き戻せない") };
        scene.RecopyFailure = recopyFails ? new("materialize", "写し直せない") : null;
        scene.Candidates = [scene.Candidate("k1")];

        var result = await JudgeAll(scene, Member(1, "k1"));

        await Assert.That(Verdicts(result)).IsEquivalentTo([verdict]);
    }

    /// <summary>検出行列を求めた走行では、元のテストの一部を観測できなかった生存を未判定にすること</summary>
    [Test]
    [Arguments(true, "Unjudged:単体変異で全テストの完了を観測できない")]
    [Arguments(false, "Survived")]
    public async Task Detection_matrix_rejects_a_survival_that_missed_an_original_test(
        bool matrix,
        string verdict
    )
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        scene.Outcomes[ReferenceScene.Original] = ReferenceScene.Passing(
            ReferenceScene.TestId,
            "t-sub"
        );
        scene.Outcomes["k1"] = ReferenceScene.Passing(ReferenceScene.TestId);

        var result = await JudgeAsync(
            scene,
            matrix,
            Roster(2),
            CancellationToken.None,
            Member(1, "k1")
        );

        await Assert.That(Verdicts(result)).IsEquivalentTo([verdict]);
    }
}
