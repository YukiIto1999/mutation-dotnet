using System.Text.RegularExpressions;
using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TypeModeling.Domain;
using static Mutation.Tests.SourceFallbackHarness;

namespace Mutation.Tests;

/// <summary>差し替えに回らない単体ソース候補が、共有した元の build と元のテストを基準に一件ずつ判定されることの検査</summary>
public sealed class SourceFallbackCohortFacts
{
    /// <summary>候補群は作業領域と元の build と元のテストを一度だけ用意し、変異ごとに build とテストの結末から判定し、実行したテストの件数を記すこと</summary>
    [Test]
    public async Task Members_share_one_original_build_and_are_judged_one_by_one()
    {
        var scene = new ReferenceScene();
        scene.Candidates =
        [
            scene.Candidate("k1"),
            scene.Candidate("k2"),
            scene.Candidate("k3"),
            scene.Candidate("k4"),
        ];
        scene.Outcomes["k1"] = ReferenceScene.Failing(ReferenceScene.TestId);
        scene.BuildFailures["k3"] = new(IReferenceBuilds.BuildStage, "CS0019");
        scene.ApplyFailures["k4"] = new("apply", "SHA-256 が一致しない");

        var result = await JudgeAll(
            scene,
            Member(1, "k1"),
            Member(2, "k2"),
            Member(3, "k3"),
            Member(4, "k4")
        );

        await Assert
            .That(Verdicts(result))
            .IsEquivalentTo([
                "Killed:reference/trx/t-add",
                "Survived",
                "CompileError:CS0019",
                "Unjudged:mutant-apply: SHA-256 が一致しない",
            ]);
        await Assert.That(scene.Prepared).IsEqualTo(1);
        await Assert
            .That(scene.Builds.Select(build => build.Built))
            .IsEquivalentTo(
                [ReferenceScene.Original, "k1", "k2", "k3"],
                CollectionOrdering.Matching
            );
        await Assert
            .That(scene.Runs.Select(run => run.Built))
            .IsEquivalentTo([ReferenceScene.Original, "k1", "k2"], CollectionOrdering.Matching);
        await Assert.That(scene.Removed).IsEqualTo(1);
        await Assert
            .That(
                result.MutantTimings.Select(timing =>
                    (timing.MutantId.Value, timing.ExecutedTests, timing.Isolated)
                )
            )
            .IsEquivalentTo([(1, 1, true), (2, 1, true), (3, 0, true), (4, 0, true)]);
    }

    /// <summary>共有の元の build の根拠は、変異ごとの根拠と同じ単体検査の置き場の下の baseline に置くこと</summary>
    [Test]
    public async Task The_shared_original_build_keeps_its_evidence_beside_the_members()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];

        await JudgeAll(scene, Member(1, "k1"));

        var batch = Regex.Match(
            scene.Builds[0].Evidence.Replace('\\', '/'),
            "/(source/[0-9a-f]{32})/baseline/",
            RegexOptions.None,
            Patience.Limit
        );
        await Assert.That(batch.Success).IsTrue();
        await Assert
            .That(scene.Builds[1].Evidence.Replace('\\', '/'))
            .Contains($"/{batch.Groups[1].Value}/1/");
    }

    /// <summary>static 初期化文脈の変異は、static の除外を指定した走行でだけ build せずに判定から外すこと</summary>
    /// <param name="excludeStatic">走行が static 初期化文脈の変異を除くか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_static_mutant_is_ignored_only_when_the_run_excludes_static(
        bool excludeStatic
    )
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2")];
        var artifact = new MutatedArtifact([], new HashSet<MutantId>(), null, 0, 0)
        {
            SourceOnly = [Member(1, "k1") with { InStaticContext = true }, Member(2, "k2")],
        };

        var result = await JudgeAsync(
            scene,
            new ExecutionSettings(1, false, excludeStatic, false),
            Roster(1),
            artifact,
            CancellationToken.None
        );

        await Assert
            .That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(excludeStatic ? new MutantVerdict.Ignored() : new MutantVerdict.Survived());
        await Assert.That(result.Verdicts[new MutantId(2)]).IsEqualTo(new MutantVerdict.Survived());
        string[] built = excludeStatic
            ? [ReferenceScene.Original, "k2"]
            : [ReferenceScene.Original, "k1", "k2"];
        await Assert
            .That(scene.Builds.Select(build => build.Built))
            .IsEquivalentTo(built, CollectionOrdering.Matching);
    }

    /// <summary>rollback で無効化した変異と、変異 assembly に織り込めない変異の両方を単体で判定し、残りの変異は判定し直さないこと</summary>
    [Test]
    public async Task Rolled_back_and_source_only_mutants_are_both_judged_alone()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2"), scene.Candidate("k3")];
        var artifact = new MutatedArtifact(
            [Member(1, "k1"), Member(2, "k2")],
            new HashSet<MutantId> { new(2) },
            null,
            0,
            0
        )
        {
            SourceOnly = [Member(3, "k3")],
        };

        var result = await JudgeAsync(scene, false, Roster(1), artifact, CancellationToken.None);

        await Assert
            .That(result.Verdicts.Keys.Select(id => id.Value).Order())
            .IsEquivalentTo([2, 3], CollectionOrdering.Matching);
        await Assert
            .That(scene.Builds.Select(build => build.Built))
            .IsEquivalentTo([ReferenceScene.Original, "k2", "k3"], CollectionOrdering.Matching);
    }

    /// <summary>元の名簿に一対一で対応した基準実行では検出を worker のテストに帰し、対応しなければ単体の結果を一度だけ別のテストとして足すこと</summary>
    [Test]
    [Arguments(true, "uid-0", 1, 0)]
    [Arguments(false, "reference/trx/t-add", 2, 1)]
    public async Task Kills_name_the_worker_test_only_when_the_roster_matches(
        bool matched,
        string killer,
        int tests,
        int index
    )
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2")];
        scene.Outcomes["k1"] = ReferenceScene.Failing(ReferenceScene.TestId);
        scene.Roster = matched
            ? Result.Succeeded(
                new Dictionary<string, int>(StringComparer.Ordinal) { [ReferenceScene.TestId] = 0 }
            )
            : null;

        var result = await JudgeAll(scene, Member(1, "k1"), Member(2, "k2"));

        var killed = (MutantVerdict.Killed)result.Verdicts[new MutantId(1)];
        await Assert.That(killed.KillerTest).IsEqualTo(killer);
        await Assert.That(killed.KillerName).IsEqualTo(matched ? null : ReferenceScene.TestId);
        await Assert.That(result.Tests.Count).IsEqualTo(tests);
        await Assert
            .That(result.Tests[index].NativeId)
            .IsEqualTo(matched ? null : ReferenceScene.TestId);
        await Assert.That(Row(result, 1)).IsEqualTo($"{index}|{index}|");
        await Assert.That(Row(result, 2)).IsEqualTo($"{index}||");
    }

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

    /// <summary>変異一件の検出行列の行の、実行を求めた・失敗した・観測できなかったテストの連番を `|` で区切った要約</summary>
    private static string Row(TargetResult result, int id)
    {
        var row = result.Detections[new MutantId(id)];
        return $"{Indexes(row.Planned)}|{Indexes(row.Failed)}|{Indexes(row.NotRun)}";

        static string Indexes(IReadOnlyList<TestIndex> indexes) =>
            string.Join(',', indexes.Select(index => index.Value));
    }
}
