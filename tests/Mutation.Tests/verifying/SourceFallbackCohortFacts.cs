using System.Text.RegularExpressions;
using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TypeModeling.Domain;
using static Mutation.Tests.SourceFallbackHarness;

namespace Mutation.Tests;

/// <summary>差し替えに回らない単体ソース候補について共有した元の build と元のテストを基準に一件ずつ判定することの検査</summary>
public sealed class SourceFallbackCohortFacts
{
    /// <summary>候補群は作業領域と元の build と元のテストを一度だけ用意し変異ごとに build とテストの結末から判定し実行したテストの件数を記すこと</summary>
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

    /// <summary>共有する元の build の根拠は変異ごとの根拠と同じ単体検査の置き場の下の baseline に置くこと</summary>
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

    /// <summary>static 初期化文脈の変異は static の除外を指定した走行でだけ build せずに判定から外すこと</summary>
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

    /// <summary>rollback で無効化した変異と変異 assembly に織り込めない変異の両方を単体で判定し残りの変異は判定し直さないこと</summary>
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

    /// <summary>元の名簿に一対一で対応した基準実行では検出を worker のテストに帰し対応しなければ単体の結果を一度だけ別のテストとして足すこと</summary>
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

    /// <summary>変異一件に対応する検出行列の行について実行を求めた・失敗した・観測できなかったテストの連番を `|` で区切った要約</summary>
    private static string Row(TargetResult result, int id)
    {
        var row = result.Detections[new MutantId(id)];
        return $"{Indexes(row.Planned)}|{Indexes(row.Failed)}|{Indexes(row.NotRun)}";

        static string Indexes(IReadOnlyList<TestIndex> indexes) =>
            string.Join(',', indexes.Select(index => index.Value));
    }
}
