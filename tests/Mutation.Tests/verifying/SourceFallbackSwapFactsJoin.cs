using System.Text.RegularExpressions;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>差し替え、検査器の拒否、増分 build の三つに分かれた候補を、振り分けの内訳、判定、根拠、時間、単体検査の変異として一つの結果に合流し、検査器の書き出しを消すこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task Swapped_rejected_and_rebuilt_mutants_join_one_result()
    {
        using var stage = new Stage(("kill", null), ("reject", null), ("accepted", null));

        var result = await stage.CompleteAsync();

        await Assert.That(result.Verdicts[new MutantId(1)]).IsEqualTo(new MutantVerdict.Killed(TestId));
        await Assert.That(result.Verdicts[new MutantId(2)]).IsEqualTo(new MutantVerdict.CompileError(ProbingBuilds.Rejection));
        await Assert.That(result.Verdicts[new MutantId(3)])
            .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure($"{Workspaces.Stage}: {Workspaces.Detail}")));
        var routed = stage.Routed!;
        await Assert.That((routed.Candidates, routed.Rejected, routed.Swapped)).IsEqualTo((3, 1, 1));
        await Assert.That(routed.Rebuilt).IsEquivalentTo([(ProbingBuilds.Unwritten, 1)]);
        await Assert.That(stage.Progress.OfType<RunProgress.SourceRebuilt>()).IsEquivalentTo([new RunProgress.SourceRebuilt(1, 1)]);
        await Assert.That(result.SourceMutantIds!.Select(id => id.Value)).IsEquivalentTo([1, 2, 3]);
        await Assert.That(result.ProbeMutantIds!.Select(id => id.Value)).IsEquivalentTo([2]);
        await Assert.That(result.MutantTimings.Where(timing => timing.MutantId.Value < 3))
            .IsEquivalentTo([new MutantTiming(new MutantId(1), 0, 1, true), new MutantTiming(new MutantId(2), 0, 0, true)]);
        var rebuilt = result.MutantTimings.Single(timing => timing.MutantId.Value == 3);
        await Assert.That((rebuilt.ExecutedTests, rebuilt.Isolated)).IsEqualTo((0, true));
        await Assert.That(result.Timings.TestingMs).IsGreaterThan(0);
        var batch = Regex.Match(result.SourceEvidence![new MutantId(1)], "^(source/[0-9a-f]{32})/1/result\\.json$", RegexOptions.None, TimeSpan.FromSeconds(1));
        await Assert.That(batch.Success).IsTrue();
        await Assert.That(result.SourceEvidence).IsEquivalentTo(new Dictionary<MutantId, string>
        {
            [new MutantId(1)] = $"{batch.Groups[1].Value}/1/result.json", [new MutantId(2)] = $"{batch.Groups[1].Value}/2/probe.json",
        });
        await Assert.That(Directory.Exists(stage.Builds.EmitDirectory)).IsFalse();
    }

    /// <summary>単体の source で判定する候補の無い生成の成果は、振り分けも合流もせず、単体検査前の結果のまま返すこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task An_artifact_without_source_candidates_is_returned_untouched()
    {
        using var stage = new Stage();

        var result = await stage.CompleteAsync();

        await Assert.That(stage.Routed).IsNull();
        await Assert.That(result.Timings).IsEqualTo(TargetTimings.None);
        await Assert.That(result.SourceMutantIds).IsNull();
    }

    /// <summary>元の全テストの写しでの確認の後に取り消されたら、どの変異も差し替えて実行せず、未実行として返すこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task Cancelling_after_the_copy_check_runs_no_swap()
    {
        using var stage = new Stage(("kill", null), ("survive", null));
        stage.Runs.OnRun = stage.Cancellation.Cancel;

        var result = await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([Runs.Original]);
        await Assert.That(result.Verdicts.Values.Distinct()).IsEquivalentTo(new MutantVerdict[] { new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()) });
        await Assert.That(stage.Routed!.Rebuilt).IsEquivalentTo([("差し替えの判定が取り消された", 2)]);
    }

    /// <summary>差し替えたテスト出力の実行は、走行の判定の厳密さが strict のときだけ strict の起動にすること</summary>
    /// <param name="mode">走行の判定の厳密さ</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments(VerificationMode.Strict)]
    [Arguments(VerificationMode.Review)]
    public async Task Swapped_runs_launch_strict_only_in_a_strict_run(VerificationMode mode)
    {
        using var stage = new Stage(("survive", null)) { Mode = mode };

        await stage.CompleteAsync();

        await Assert.That(stage.Runs.Strict).IsEquivalentTo([mode == VerificationMode.Strict, mode == VerificationMode.Strict]);
    }
}
