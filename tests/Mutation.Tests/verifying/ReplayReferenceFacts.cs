using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>単独の reference が元と変異の build とテストの結末から判定を作り、判定できない入力を止めることの検査</summary>
public sealed class ReplayReferenceFacts
{
    /// <summary>変異の鍵なしのテスト識別子の指定を、作業領域を作る前に拒むこと</summary>
    [Test]
    public async Task Test_uids_without_a_mutant_key_are_refused_before_copying()
    {
        var scene = new ReferenceScene();

        var failure = await Failure(scene, scene.Request(null, "uid-1"));

        await Assert.That(failure.Stage).IsEqualTo("request");
        await Assert.That(scene.Prepared).IsEqualTo(0);
    }

    /// <summary>作業領域は保持を求めた走行でだけ残ること</summary>
    [Test]
    [Arguments(false, 1)]
    [Arguments(true, 0)]
    public async Task The_workspace_is_removed_unless_kept(bool keep, int removed)
    {
        var scene = new ReferenceScene();

        _ = await new ReplayReference(scene, scene, scene, scene, scene).ExecuteAsync(
            scene.Request(null) with
            {
                KeepWorkspace = keep,
            },
            _ => { },
            CancellationToken.None
        );

        await Assert.That(scene.Removed).IsEqualTo(removed);
    }

    /// <summary>一覧は列挙した全候補を数え、鍵を持つ候補だけを実行できる数に数え、文書の指定では列挙をその文書に絞ること</summary>
    [Test]
    [Arguments(null, 3, 2)]
    [Arguments("Rules.cs", 2, 1)]
    public async Task A_listing_counts_keyed_candidates_as_executable(
        string? document,
        int count,
        int executable
    )
    {
        var scene = new ReferenceScene();
        scene.Candidates =
        [
            scene.Candidate("k1"),
            scene.Candidate(null),
            scene.Candidate("k2", "Other.cs"),
        ];
        var request = scene.Request(null) with
        {
            SelectedDocument = document is null ? null : scene.Document(document),
        };

        var outcome = await new ReplayReference(scene, scene, scene, scene, scene).ExecuteAsync(
            request,
            _ => { },
            CancellationToken.None
        );

        await Assert.That(outcome.IsFailed(out _, out var listed)).IsFalse();
        await Assert
            .That(listed)
            .IsEqualTo(
                new ReferenceOutcome.Listed(
                    Path.Combine(request.Output, "candidates.json"),
                    count,
                    executable
                )
            );
    }

    /// <summary>判定に進めない選択は、変異を build せず判定も書かずに選択の失敗とし、作業領域を消すこと</summary>
    [Test]
    [Arguments("unknown-key")]
    [Arguments("uncopied-document")]
    [Arguments("vstest-uid")]
    public async Task Selections_that_cannot_be_judged_fail_without_a_mutant_build(string selection)
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var request = scene.Request("k1");
        switch (selection)
        {
            case "unknown-key":
                request = request with { MutantKey = "k9" };
                break;
            case "uncopied-document":
                request = request with { SelectedDocument = scene.Document("Generated.cs") };
                break;
            default:
                scene.Launch = scene.Launch with { Runner = NativeRunner.Vstest };
                request = request with { TestUids = [ReferenceScene.TestId] };
                break;
        }

        var failure = await Failure(scene, request);

        await Assert.That(failure.Stage).IsEqualTo("select");
        await Assert
            .That(scene.Builds.Select(build => build.Built))
            .IsEquivalentTo([ReferenceScene.Original]);
        await Assert.That(scene.Written).IsEmpty();
        await Assert.That(scene.Removed).IsEqualTo(1);
    }

    /// <summary>鍵の一致した候補を、変異の build とテストの結末から判定すること</summary>
    /// <remarks>build の段の失敗だけを compile error とし、他の段の失敗とテストの起動の変化は未判定にする</remarks>
    [Test]
    [Arguments("killed", "Killed:t-add")]
    [Arguments("survived", "Survived")]
    [Arguments("rejected", "CompileError:CS0019")]
    [Arguments("unapplied", "Unjudged:mutant-apply")]
    [Arguments("relaunched", "Unjudged:launch-changed")]
    public async Task The_keyed_candidate_is_judged_from_its_build_and_tests(
        string mutation,
        string verdict
    )
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1"), scene.Candidate("k2")];
        switch (mutation)
        {
            case "killed":
                scene.Outcomes["k2"] = ReferenceScene.Failing(ReferenceScene.TestId);
                break;
            case "rejected":
                scene.BuildFailures["k2"] = new(IReferenceBuilds.BuildStage, "CS0019");
                break;
            case "unapplied":
                scene.ApplyFailures["k2"] = new("apply", "SHA-256 が一致しない");
                break;
            case "relaunched":
                scene.Launches["k2"] = scene.Launch with { TargetPath = "Moved.dll" };
                break;
            default:
                break;
        }

        var judged = await Judged(scene, scene.Request("k2"));

        await Assert.That(Describe(judged.Verdict)).IsEqualTo(verdict);
        await Assert.That(judged.Observation.Mutant.Key).IsEqualTo("k2");
        await Assert.That(scene.Written.Single().Verdict).IsEqualTo(judged.Verdict);
    }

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

    /// <summary>判定の要約。検出は検出したテスト、compile error は詳細、未判定は理由を添える</summary>
    internal static string Describe(ReferenceVerdict verdict) =>
        verdict switch
        {
            ReferenceVerdict.Killed killed =>
                $"Killed:{string.Join(',', killed.By.Select(test => test.TestId))}",
            ReferenceVerdict.Survived => "Survived",
            ReferenceVerdict.CompileError rejected => $"CompileError:{rejected.Detail}",
            ReferenceVerdict.Unjudged unjudged => $"Unjudged:{unjudged.Reason}",
        };

    /// <summary>判定まで進んだ操作の結果</summary>
    internal static async Task<ReferenceOutcome.Judged> Judged(
        ReferenceScene scene,
        ReferenceRequest request,
        CancellationToken cancellation = default
    )
    {
        var outcome = await new ReplayReference(scene, scene, scene, scene, scene).ExecuteAsync(
            request,
            _ => { },
            cancellation
        );
        return outcome.IsFailed(out var failed, out var value)
            ? throw new InvalidOperationException(
                $"{failed.Failure.Stage}: {failed.Failure.Detail}"
            )
            : (ReferenceOutcome.Judged)value;
    }

    /// <summary>失敗した操作の失敗</summary>
    private static async Task<ReferenceFailure> Failure(
        ReferenceScene scene,
        ReferenceRequest request,
        CancellationToken cancellation = default
    )
    {
        var outcome = await new ReplayReference(scene, scene, scene, scene, scene).ExecuteAsync(
            request,
            _ => { },
            cancellation
        );
        return outcome.IsFailed(out var failed, out _)
            ? failed.Failure
            : throw new InvalidOperationException("操作が成功した");
    }
}
