using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>単体検査を合流した対象の、保存するテストの名簿と、基準実行の省略の検査</summary>
public sealed class RunMutationTestingSourceFacts
{
    /// <summary>元の名簿に対応しない単体結果のテストは元の観測と分けて保存し、基準実行に失敗した対象の結果だけは全体の再構築を許さないこと</summary>
    /// <param name="observed">基準実行に成功したか</param>
    /// <param name="roster">保存した元の名簿。観測が無ければ空</param>
    /// <param name="verdicts">変異の順の判定の名前</param>
    [Test]
    [Arguments(true, "test-0", "Killed,Survived")]
    [Arguments(false, "", "Unjudged,Survived")]
    public async Task Native_tests_are_saved_apart_from_the_worker_roster(bool observed, string roster, string verdicts)
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var fake = new FakePipeline("Target")
        {
            SourceOnly = [SourceFallbackHarness.Member(1, "k1")],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            OnObserve = observed ? null : _ => Result.Failed<PipelineFailure>(new PipelineFailure.WorkerFailed("終了コード 134")),
        };

        var result = await fake.Workflow.ExecuteAsync(fake.Request(), _ => { });

        await Assert.That(!result.IsFailed(out _, out var run) && run.Completed.Single().Timings.TestingMs > 0).IsTrue();
        var saved = fake.Saved.Single();
        await Assert.That(string.Join(',', saved.Baseline?.Roster.Ids ?? [])).IsEqualTo(roster);
        await Assert.That(saved.AddedTests.Select(test => test.Id)).IsEquivalentTo((string?[])["reference/trx/t-add"]);
        await Assert.That(saved.SourceReplayed.Select(id => id.Value)).IsEquivalentTo([1]);
        await Assert.That(saved.Rebuildable).IsEqualTo(observed);
        await Assert.That(saved.Mutants.Select(mutant => saved.Verdicts[mutant.Id].GetType().Name))
            .IsEquivalentTo(verdicts.Split(','), CollectionOrdering.Matching);
    }

    /// <summary>schemata を組めなかった対象は、基準実行をせずに単体検査だけで判定すること</summary>
    [Test]
    public async Task A_target_without_schemata_skips_the_baseline()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var fake = new FakePipeline("Target")
        {
            Mutants = [],
            SourceOnly = [SourceFallbackHarness.Member(1, "k1")],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            SchemataFailure = "CS0101",
        };

        var result = await fake.Workflow.ExecuteAsync(fake.Request(), _ => { });

        await Assert.That(result.IsFailed(out _, out _)).IsFalse();
        await Assert.That(fake.Observed).IsEmpty();
        await Assert.That(fake.Saved.Single().Mutants.Select(mutant => mutant.Id.Value)).IsEquivalentTo([1]);
    }
}
