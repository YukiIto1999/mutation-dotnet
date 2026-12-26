using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>単体検査を合流した対象の、保存するテストの名簿と、単体検査の前提になる基準実行の検査</summary>
public sealed class RunMutationTestingSourceFacts
{
    /// <summary>元の名簿に対応しない単体結果のテストは元の観測と分けて保存すること</summary>
    [Test]
    public async Task Native_tests_are_saved_apart_from_the_worker_roster()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var fake = new FakePipeline("Target")
        {
            SourceOnly = [SourceFallbackHarness.Member(1, "k1")],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
        };

        var result = await fake.Workflow.ExecuteAsync(fake.Request(), _ => { });

        await Assert.That(!result.IsFailed(out _, out var run) && run.Completed.Single().Timings.TestingMs > 0).IsTrue();
        var saved = fake.Saved.Single();
        await Assert.That(saved.Baseline.Roster.Ids).IsEquivalentTo(["test-0"]);
        await Assert.That(saved.AddedTests.Select(test => test.Id)).IsEquivalentTo((string?[])["reference/trx/t-add"]);
        await Assert.That(saved.SourceReplayed.Select(id => id.Value)).IsEquivalentTo([1]);
        await Assert.That(saved.Mutants.Select(mutant => saved.Verdicts[mutant.Id].GetType().Name))
            .IsEquivalentTo(["Killed", "Survived"], CollectionOrdering.Matching);
    }

    /// <summary>織り込む変異が無くても schemata を組めなくても、元のテストの観測に失敗した対象では単体検査を始めず、その失敗を対象の帰結にすること</summary>
    /// <param name="schemataFailure">schemata を組めなかった理由。組む変異が無かっただけなら不在</param>
    [Test]
    [Arguments(null)]
    [Arguments("CS0101")]
    public async Task A_failed_baseline_stops_the_source_replay_too(string? schemataFailure)
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var failure = new PipelineFailure.WorkerFailed("original baseline did not pass 1 of 2 tests: B");
        var fake = new FakePipeline("Target")
        {
            Mutants = [],
            SourceOnly = [SourceFallbackHarness.Member(1, "k1")],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            SchemataFailure = schemataFailure,
            OnObserve = _ => Result.Failed<PipelineFailure>(failure),
        };

        var result = await fake.Workflow.ExecuteAsync(fake.Request(), _ => { });

        await Assert.That(!result.IsFailed(out _, out var run) && run.Outcomes.Single() is TargetOutcome.Failed failed && failed.Failure == failure).IsTrue();
        await Assert.That(scene.Builds).IsEmpty();
        await Assert.That(fake.Saved).IsEmpty();
    }

    /// <summary>schemata を組めなかった対象は、元のテストの成功を確かめてから単体検査だけで判定すること</summary>
    [Test]
    public async Task A_target_without_schemata_is_judged_by_source_builds_after_the_baseline()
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
        await Assert.That(fake.Observed).IsEquivalentTo(["Target"]);
        await Assert.That(fake.Saved.Single().Mutants.Select(mutant => mutant.Id.Value)).IsEquivalentTo([1]);
    }
}
