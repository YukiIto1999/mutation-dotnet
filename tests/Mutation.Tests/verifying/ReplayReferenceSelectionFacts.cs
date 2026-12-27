using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>単体の基準経路が走らせるテストの組と証跡の置き場、および元の名簿との照合の検査</summary>
public sealed class ReplayReferenceSelectionFacts
{
    /// <summary>テスト識別子を指定した実行は、元と変異の両方で指定を渡し、変異の実行が指定外のテストを記録すれば検出にしないこと</summary>
    [Test]
    public async Task A_uid_selected_mutant_run_that_records_other_tests_is_unjudged()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        scene.Outcomes["k1"] = ReferenceScene.Failing("t-other", ReferenceScene.TestId);

        var judged = await ReplayReferenceFacts.Judged(
            scene,
            scene.Request("k1", ReferenceScene.TestId)
        );

        await Assert
            .That(ReplayReferenceFacts.Describe(judged.Verdict))
            .IsEqualTo("Unjudged:uid-selection-mismatch");
        await Assert
            .That(scene.Runs.Select(run => string.Join(',', run.Uids)))
            .IsEquivalentTo([ReferenceScene.TestId, ReferenceScene.TestId]);
    }

    /// <summary>trait で除いたテストがある実行は、元の名簿だけを走らせ、名簿の外のテストを記録した変異の実行を判定しないこと</summary>
    [Test]
    [Arguments(true, ReferenceScene.TestId, "Unjudged:uid-selection-mismatch")]
    [Arguments(false, "", "Survived")]
    public async Task A_roster_selection_runs_only_the_roster_and_rejects_strangers(
        bool excluded,
        string uids,
        string verdict
    )
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        scene.Outcomes["k1"] = ReferenceScene.Passing(ReferenceScene.TestId, "t-slow");
        var request = scene.Request("k1") with
        {
            RosterSelection = excluded ? [ReferenceScene.TestId] : null,
        };

        var judged = await ReplayReferenceFacts.Judged(scene, request);

        await Assert.That(ReplayReferenceFacts.Describe(judged.Verdict)).IsEqualTo(verdict);
        await Assert
            .That(scene.Runs.Select(run => string.Join(',', run.Uids)))
            .IsEquivalentTo([uids, uids]);
    }

    /// <summary>build とテストの証跡は中間物の置き場か出力先の reference/evidence に段ごとに置き、中間物の置き場を使う走行だけが結果を出力先へ公開すること</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Evidence_goes_to_the_diagnostics_or_the_output_per_phase(bool diagnostics)
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var request = scene.Request("k1") with
        {
            DiagnosticOutput = diagnostics ? Path.Combine(scene.Root, "scratch-diag") : null,
        };
        var published = Path.Combine(request.Output, "reference", "evidence");
        var evidence = request.DiagnosticOutput ?? published;

        string[] publications = diagnostics
            ?
            [
                Path.Combine(published, "baseline", "results"),
                Path.Combine(published, "mutant", "results"),
            ]
            : ["none", "none"];

        _ = await ReplayReferenceFacts.Judged(scene, request);

        await Assert
            .That(scene.Builds.Select(build => build.Evidence))
            .IsEquivalentTo([Path.Combine(evidence, "baseline"), Path.Combine(evidence, "mutant")]);
        await Assert
            .That(scene.Runs.Select(run => run.Results))
            .IsEquivalentTo([
                Path.Combine(evidence, "baseline", "results"),
                Path.Combine(evidence, "mutant", "results"),
            ]);
        await Assert
            .That(scene.Runs.Select(run => run.Published ?? "none"))
            .IsEquivalentTo(publications);
    }

    /// <summary>元の名簿と単体ビルドの基準実行の照合で、名簿の種類ごとに対応を確かめられない場合を未判定の理由で区別すること</summary>
    /// <remarks>配備済みの名簿は導出を確かめられなければ未判定にし、worker の名簿は導出できない起動なら別のテストとして記録する</remarks>
    [Test]
    [Arguments("deployed-count", "deployed-baseline-mismatch")]
    [Arguments("deployed-unverifiable", "deployed-baseline-identity")]
    [Arguments("worker-unverifiable", "none")]
    [Arguments("worker-missing-uid", "worker-baseline-identity")]
    [Arguments("worker-unmapped", "worker-baseline-identity")]
    [Arguments("worker-mapped", "none")]
    public async Task Roster_correlation_problems_are_told_apart(string roster, string reason)
    {
        var scene = new ReferenceScene();
        var deployed = roster.StartsWith("deployed", StringComparison.Ordinal);
        var observed = new List<TestCaseInfo> { Observed(0, "uid-1", deployed) };
        switch (roster)
        {
            case "deployed-count":
                observed.Add(Observed(1, "uid-2", deployed));
                break;
            case "worker-missing-uid":
                observed.Add(Observed(1, null, deployed));
                scene.Roster = Mapped();
                break;
            case "worker-unmapped":
                scene.Roster = Result.Failed(new ReferenceFailure("select", "UID を導出できない"));
                break;
            case "worker-mapped":
                scene.Roster = Mapped();
                break;
            default:
                break;
        }
        var baseline =
            roster == "worker-missing-uid"
                ? ReferenceScene.Passing(ReferenceScene.TestId, "t-sub")
                : ReferenceScene.Passing(ReferenceScene.TestId);

        var problem = ReplayReference.BaselineProblem(
            scene,
            observed,
            scene.Launch,
            baseline,
            null,
            out var positions
        );

        await Assert.That(problem?.Reason ?? "none").IsEqualTo(reason);
        await Assert.That(positions is not null).IsEqualTo(roster == "worker-mapped");
    }

    /// <summary>名簿の一件。配備済みなら native の識別子も持つ</summary>
    private static TestCaseInfo Observed(int index, string? uid, bool deployed) =>
        new(new TestIndex(index), ReferenceScene.TestId, 1, uid)
        {
            NativeId = deployed ? ReferenceScene.TestId : null,
        };

    /// <summary>元の名簿の先頭へ対応した導出</summary>
    private static Result<Dictionary<string, int>, ReferenceFailure> Mapped() =>
        Result.Succeeded(
            new Dictionary<string, int>(StringComparer.Ordinal) { [ReferenceScene.TestId] = 0 }
        );
}
