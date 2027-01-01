using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>走行が段階ごとに伝える進行の通知の列の検査</summary>
public sealed class RunMutationTestingProgressFacts
{
    /// <summary>
    /// build の完了の後に対象ごとに伝える内容とその順序の検査
    /// 1 からの番号と総数で開始を伝えること
    /// 前回の保存を再利用した対象だけに一致を伝えること
    /// 生成した対象には単体ソースの候補を含む変異の件数と元のテストの件数と継承した件数と織り込んだ変異の実行の件数とその後に残る単体ソースの候補の件数を伝えること
    /// </summary>
    [Test]
    public async Task Progress_reports_the_stages_of_each_target_in_order()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k2")];
        Mutant[] mutants = [FakePipeline.MutantOf(0), FakePipeline.MutantOf(1)];
        var observed = FakePipeline.ProfileOf(mutants);
        var pipeline = new FakePipeline("A", "B")
        {
            Mutants = mutants,
            SourceOnly = [SourceFallbackHarness.Member(2, "k2")],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            Baseline = new BaselineProfile(
                [.. observed.Tests, new TestCaseInfo(new TestIndex(1), "Calc.Sub", 1)],
                new TestRoster(["test-0", "test-1"], [10, 10]),
                observed.Coverage,
                observed.SuiteMs
            ),
            OnRebuild = name => name == "A" ? FakePipeline.RebuiltResult(name, mutants) : null,
        };
        var progress = new List<RunProgress>();

        var run = await pipeline.Workflow.ExecuteAsync(
            pipeline.Request(withBaseline: true, FakePipeline.Review),
            progress.Add,
            CancellationToken.None
        );

        await Assert.That(run.IsFailed(out _, out _)).IsFalse();
        await Assert
            .That(progress.Select(Describe).OfType<string>())
            .IsEquivalentTo(
                [
                    "build",
                    "start A 1/2",
                    "matched",
                    "start B 2/2",
                    "generated 3",
                    "baseline 2",
                    "inherited 0",
                    "planned 2 then 1",
                ],
                CollectionOrdering.Matching
            );
    }

    /// <summary>この検査が見る段階の通知の一行の要約(他の通知は不在)</summary>
    /// <param name="progress">走行の通知</param>
    /// <returns>段階と件数の要約</returns>
    private static string? Describe(RunProgress progress) =>
        progress switch
        {
            RunProgress.BuildCompleted => "build",
            RunProgress.TargetStarted started =>
                $"start {started.Name} {started.Index}/{started.Total}",
            RunProgress.SnapshotMatched => "matched",
            RunProgress.MutantsGenerated generated => $"generated {generated.Mutants}",
            RunProgress.BaselineCompleted baseline => $"baseline {baseline.Tests}",
            RunProgress.VerdictsInherited inherited => $"inherited {inherited.Count}",
            RunProgress.ExecutionPlanned planned =>
                $"planned {planned.Planned} then {planned.SourceCandidates}",
            _ => null,
        };
}
