using System.Diagnostics;
using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>変異 assembly を作らない対象について配備済みのテスト実行体の native 実行を元の基準とする検査</summary>
public sealed class DeployedOriginalFacts
{
    /// <summary>発見した元の UID の全件が native 実行で成功すれば worker の基準実行をせずにその名簿を元の名簿として単体検査すること</summary>
    /// <param name="excluded">除くテストの trait(無ければ空)</param>
    /// <param name="selection">native 実行に渡す UID</param>
    [Test]
    [Arguments("", "")]
    [Arguments("Category=Medium", ReferenceScene.TestId)]
    public async Task The_native_run_of_the_deployed_tests_becomes_the_original_roster(
        string excluded,
        string selection
    )
    {
        var scene = Scene();
        scene.Outcomes["k1"] = ReferenceScene.Failing(ReferenceScene.TestId);
        var fake = Pipeline(
            scene,
            () =>
                Result.Succeeded(
                    new DiscoveredRoster([ReferenceScene.TestId], excluded.Length == 0 ? 0 : 2)
                )
        );
        var reported = new List<RunProgress>();
        var execution = new ExecutionSettings(1, false, false, false) with
        {
            ExcludedTestTraits = TestTraitExclusion.From(excluded.Length == 0 ? [] : [excluded]),
        };

        var result = await fake.Workflow.ExecuteAsync(
            fake.Request(execution: execution),
            reported.Add
        );

        await Assert
            .That(Judged(result).Verdicts[new MutantId(1)])
            .IsEqualTo(new MutantVerdict.Killed(ReferenceScene.TestId));
        await Assert.That(fake.Observed).IsEmpty();
        await Assert.That(scene.Runs[0].Built).IsEqualTo(ReferenceScene.Original);
        await Assert.That(string.Join(',', scene.Runs[0].Uids)).IsEqualTo(selection);
        await Assert
            .That(fake.Saved.Single().Baseline.Roster.Ids)
            .IsEquivalentTo([ReferenceScene.TestId]);
        var baseline = reported.OfType<RunProgress.BaselineCompleted>().Single();
        await Assert
            .That((baseline.Tests, baseline.ExcludedByTrait))
            .IsEqualTo((1, excluded.Length == 0 ? 0 : 2));
    }

    /// <summary>元の名簿の根拠が得られなければ単体検査を始めず判定も保存もせずにその理由を対象の失敗にすること</summary>
    /// <param name="cause">根拠が得られない原因</param>
    /// <param name="reason">失敗の理由の始まり</param>
    /// <param name="ran">native 実行までの回数</param>
    [Test]
    [Arguments("discovery", "終了コード 134", 0)]
    [Arguments("identity", "deployed-identity: 同じ識別子になる", 0)]
    [Arguments("failure", "baseline-failures: ", 1)]
    [Arguments("roster", "uid-selection-mismatch: ", 1)]
    public async Task An_original_without_a_proven_roster_judges_nothing(
        string cause,
        string reason,
        int ran
    )
    {
        var scene = Scene();
        scene.UnmappedIds =
            cause == "identity" ? new ReferenceFailure("identity", "同じ識別子になる") : null;
        if (cause == "failure")
            scene.Outcomes[ReferenceScene.Original] = ReferenceScene.Failing(ReferenceScene.TestId);
        if (cause == "roster")
            scene.Outcomes[ReferenceScene.Original] = ReferenceScene.Passing("t-other");
        var fake = Pipeline(
            scene,
            () =>
                cause == "discovery"
                    ? Result.Failed<PipelineFailure>(
                        new PipelineFailure.WorkerFailed("終了コード 134")
                    )
                    : Result.Succeeded(new DiscoveredRoster([ReferenceScene.TestId], 0))
        );

        var result = await fake.Workflow.ExecuteAsync(fake.Request(), _ => { });

        await Assert.That(result.IsFailed(out _, out var run)).IsFalse();
        var detail = ((TargetOutcome.Failed)run!.Outcomes.Single()).Failure switch
        {
            PipelineFailure.WorkerFailed worker => worker.Reason,
            PipelineFailure.NativeBaselineFailed native => native.Reason,
            var other => other.ToString(),
        };
        await Assert.That(detail).StartsWith(reason);
        await Assert.That(fake.Saved).IsEmpty();
        await Assert.That(scene.Runs.Count).IsEqualTo(ran);
        await Assert.That(scene.Builds).IsEmpty();
    }

    /// <summary>元の基準で失敗した対象の所要時間が発見と native 実行にかかった時間を含むこと</summary>
    [Test]
    public async Task The_time_spent_on_a_failed_original_is_recorded()
    {
        var spent = TimeSpan.Zero;
        void Spend()
        {
            var started = Stopwatch.GetTimestamp();
            _ = SpinWait.SpinUntil(() => false, TimeSpan.FromMilliseconds(30));
            spent += Stopwatch.GetElapsedTime(started);
        }

        var scene = Scene();
        scene.Outcomes[ReferenceScene.Original] = ReferenceScene.Failing(ReferenceScene.TestId);
        scene.OnRun = _ => Spend();
        var fake = Pipeline(
            scene,
            () =>
            {
                Spend();
                return Result.Succeeded(new DiscoveredRoster([ReferenceScene.TestId], 0));
            }
        );

        var result = await fake.Workflow.ExecuteAsync(fake.Request(), _ => { });

        await Assert.That(result.IsFailed(out _, out var run)).IsFalse();
        await Assert
            .That(((TargetOutcome.Failed)run!.Outcomes.Single()).ElapsedMs)
            .IsGreaterThanOrEqualTo(spent.TotalMilliseconds);
    }

    /// <summary>発見か native 実行の最中に取り消されたら失敗した基準とせずに対象を中断とすること</summary>
    /// <param name="duringDiscovery">発見の最中の取り消しか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_cancellation_during_the_deployed_baseline_interrupts_the_target(
        bool duringDiscovery
    )
    {
        using var cancellation = new CancellationTokenSource();
        var scene = Scene();
        scene.OnRun = _ => cancellation.Cancel();
        var fake = Pipeline(
            scene,
            () =>
            {
                if (duringDiscovery)
                    cancellation.Cancel();
                return Result.Succeeded(new DiscoveredRoster([ReferenceScene.TestId], 0));
            }
        );

        var result = await fake.Workflow.ExecuteAsync(fake.Request(), _ => { }, cancellation.Token);

        await Assert.That(result.IsFailed(out _, out var run)).IsFalse();
        await Assert
            .That(
                run!.Outcomes.Single()
                    is TargetOutcome.Failed { Failure: PipelineFailure.Interrupted }
            )
            .IsTrue();
        await Assert.That(scene.Runs.Count).IsEqualTo(duringDiscovery ? 0 : 1);
    }

    /// <summary>単体の source で判定する候補を一つ列挙できて単体の build でも元の UID を検証できる基準経路</summary>
    private static ReferenceScene Scene()
    {
        var scene = new ReferenceScene
        {
            Roster = Result.Succeeded(new Dictionary<string, int> { [ReferenceScene.TestId] = 0 }),
        };
        scene.Candidates = [scene.Candidate("k1")];
        return scene;
    }

    /// <summary>
    /// 単体ソースの候補だけを持ち変異 assembly を作らない MTP の対象
    /// 連番 2 の変異があるのは static 初期化文脈
    /// </summary>
    private static FakePipeline Pipeline(
        ReferenceScene scene,
        Func<Result<DiscoveredRoster, PipelineFailure>> discover
    ) =>
        new("Target")
        {
            Mutants = [],
            SourceOnly =
            [
                SourceFallbackHarness.Member(1, "k1"),
                SourceFallbackHarness.Member(2, "k2") with
                {
                    InStaticContext = true,
                },
            ],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            Deployed = NativeRunner.TestingPlatformApplication,
            OnDiscover = discover,
        };

    /// <summary>判定まで進んだ唯一の対象の結果</summary>
    private static TargetResult Judged(Result<MutationRunResult, PipelineFailure> result) =>
        result.IsFailed(out var failure, out var run)
            ? throw new InvalidOperationException(failure.Failure.ToString())
            : ((TargetOutcome.Completed)run.Outcomes.Single()).Result;
}
