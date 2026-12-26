using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>単体検査を合流した対象の、保存するテスト名簿と被覆の観測の検査</summary>
public sealed class RunMutationTestingSourceFacts
{
    /// <summary>元の名簿に対応しない単体結果のテストは worker の名簿に続けて保存し、被覆を観測していない変異だけを未観測とすること</summary>
    /// <remarks>名簿の件数がテストの件数と食い違えば、全変異を判定した後の保存で走行が落ちる</remarks>
    [Test]
    [Arguments(true, "test-0,reference/trx/t-add", "1", "Killed,Survived")]
    [Arguments(false, "reference/trx/t-add", "0,1", "Unjudged,Survived")]
    public async Task Native_tests_are_saved_after_the_worker_roster(bool observed, string roster, string unknown, string verdicts)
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

        await Assert.That(result.IsFailed(out _, out _)).IsFalse();
        var saved = fake.Saved.Single();
        await Assert.That(string.Join(',', saved.Baseline.Roster.Ids)).IsEqualTo(roster);
        await Assert.That(string.Join(',', saved.Baseline.Coverage.UnknownMutants!.Select(id => id.Value).Order())).IsEqualTo(unknown);
        await Assert.That(saved.Mutants.Select(mutant => saved.Verdicts[mutant.Id].GetType().Name))
            .IsEquivalentTo(verdicts.Split(','), CollectionOrdering.Matching);
        await Assert.That(saved.Identity).IsNull();
    }

    /// <summary>基準実行で被覆を観測できなかった変異は、単体で判定した変異と共に、未観測のまま保存し、基準実行の所要時間の実測を保つこと</summary>
    [Test]
    public async Task Coverage_the_baseline_did_not_observe_stays_unknown_after_the_join()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var observed = FakePipeline.ProfileOf([FakePipeline.MutantOf(0)]);
        var fake = new FakePipeline("Target")
        {
            Mutants = [FakePipeline.MutantOf(0)],
            Baseline = new BaselineProfile(
                observed.Tests, observed.Roster, observed.Coverage with { UnknownMutants = new HashSet<MutantId> { new(0) } }, 7),
            SourceOnly = [SourceFallbackHarness.Member(1, "k1")],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
        };

        var result = await fake.Workflow.ExecuteAsync(fake.Request(), _ => { });

        await Assert.That(result.IsFailed(out _, out _)).IsFalse();
        await Assert.That(fake.Saved.Single().Baseline.Coverage.UnknownMutants!.Select(id => id.Value).Order())
            .IsEquivalentTo([0, 1], CollectionOrdering.Matching);
        await Assert.That(fake.Saved.Single().Baseline.SuiteMs).IsEqualTo(7);
    }

    /// <summary>
    /// 単体検査を合流する対象だけが、判定を継承せず 再利用の同一性を持たない記録を始め 合流の後に保存し、
    /// 合流しない対象は前回の判定を継承し 同一性を持つ記録だけを残すこと
    /// </summary>
    /// <param name="sourceOnly">単体ソースの候補を持つか</param>
    /// <param name="closure">記録の再利用の同一性の閉包。不在なら同一性なし</param>
    /// <param name="saved">合流の後の保存の件数</param>
    [Test]
    [Arguments(false, "closure:Target", 0)]
    [Arguments(true, null, 1)]
    public async Task Only_a_joined_target_skips_inheritance_and_saves_after_the_join(bool sourceOnly, string? closure, int saved)
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var fake = new FakePipeline("Target")
        {
            SourceOnly = sourceOnly ? [SourceFallbackHarness.Member(1, "k1")] : [],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
        };

        var result = await fake.Workflow.ExecuteAsync(fake.Request(withBaseline: true, FakePipeline.Review), _ => { });

        await Assert.That(result.IsFailed(out _, out _)).IsFalse();
        await Assert.That(fake.Inherited.Count).IsEqualTo(1 - saved);
        await Assert.That(fake.Begun.Single().Identity?.Closure).IsEqualTo(closure);
        await Assert.That(fake.Saved.Count).IsEqualTo(saved);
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
