using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.ShardedBaselineScript;

namespace Mutation.Tests;

/// <summary>複数 shard の基準観測の集計と不正な発見応答の拒否の検査</summary>
/// <remarks>
/// 台本に基づく実 process の worker による観測
/// 連番ごとに異なる状態と所要時間を持つ 16 件の入力
/// </remarks>
public sealed class BaselineExecutionFacts
{
    /// <summary>baseline の収集失敗を返すテストの連番</summary>
    private const int FailingTest = 5;

    /// <summary>二つの shard にまたがる baseline 失敗のテスト連番</summary>
    private static readonly int[] FailedTests = [3, 8, 13];

    /// <summary>全 shard の観測が実行計画と被覆の帰属に反映されることの検査</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task Observations_of_every_shard_are_kept_with_their_coverage_attribution_and_outcome()
    {
        using var run = new ScriptedWorkerRun([
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(AllIds())),
            .. BaselineScript(Enumerable.Range(0, TestCount)),
        ]);

        var execution = await run.BaselineAsync(Concurrency);

        await Assert.That(WorkerFailureReason(execution)).IsNull();
        await Assert.That(execution.Outcome.IsFailed(out _, out var profile)).IsFalse();
        var baseline =
            profile
            ?? throw new InvalidOperationException("The baseline observation was not returned.");
        var (order, budget) = SharedMutantResidentSlice(baseline);
        await Assert
            .That(
                order
                    .Select(profile.Roster.Id)
                    .SequenceEqual(["suite-02", "suite-05", "suite-08", "suite-11", "suite-14"])
            )
            .IsTrue();
        await Assert.That(budget).IsEqualTo(2320d);
        await Assert.That(HitLimits.For(profile.Roster, order)).IsEqualTo(319600L);

        await Assert
            .That(CoveringIds(profile, SharedMutant))
            .IsEquivalentTo(
                SharedCoverageTests.Select(IdOf).Order(StringComparer.Ordinal).ToArray()
            );
        await Assert
            .That(
                Enumerable
                    .Range(0, TestCount)
                    .Select(test => string.Join(',', CoveringIds(profile, OwnMutant(test))))
                    .SequenceEqual(AllIds())
            )
            .IsTrue();
        await Assert.That(CoveringIds(profile, StaticMutant)).IsEmpty();
        await Assert.That(CoveringIds(profile, AmbientOfSecondTest)).IsEmpty();

        await Assert
            .That(TriggeringIds(profile, StaticMutant))
            .IsEquivalentTo([IdOf(FirstTriggerTest), IdOf(SecondTriggerTest)]);
        await Assert
            .That(TriggeringIds(profile, StaticOnlyMutant))
            .IsEquivalentTo([IdOf(SecondTriggerTest)]);
        await Assert.That(TriggeringIds(profile, SharedMutant)).IsEmpty();
        await Assert
            .That(profile.Coverage.AmbientMutants.Select(mutant => mutant.Value).ToArray())
            .IsEquivalentTo([
                StaticMutant,
                StaticOnlyMutant,
                AmbientOfFirstTest,
                AmbientOfSecondTest,
            ]);

        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>どの shard のテストが成功しなくても、その名前を全て挙げた失敗になり、観測を返さないことの検査</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task Failed_tests_of_every_shard_fail_the_baseline_by_name()
    {
        using var run = new ScriptedWorkerRun([
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(AllIds())),
            .. BaselineScript(Enumerable.Range(0, TestCount), FailedTests),
        ]);

        var execution = await run.BaselineAsync(Concurrency);

        await Assert
            .That(WorkerFailureReason(execution))
            .StartsWith(
                "inactive baseline did not pass 3 of 16 tests: Calc.Case03, Calc.Case08, Calc.Case13\n"
            );
    }

    /// <summary>一つの shard の収集失敗を他の成功で隠さないことの検査</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_failing_shard_fails_the_baseline_with_the_worker_reason()
    {
        const string workerError = "Shard.Boom.4b8e0a17";
        using var run = new ScriptedWorkerRun([
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(AllIds())),
            .. BaselineScript(Enumerable.Range(0, TestCount).Where(test => test != FailingTest)),
            ScriptedWorkerRun.BaselineFailure(IdOf(FailingTest), workerError),
        ]);

        var execution = await run.BaselineAsync(Concurrency);

        await Assert.That(WorkerFailureReason(execution)).Contains(workerError);
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>不正な種類の発見応答を入力データ付きの診断で拒否することの検査</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_discover_answer_of_another_kind_is_rejected_naming_the_offending_data()
    {
        const string offendingKiller = "Offending.Killer.9d3f1c7a";
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.DiscoverAnswer(
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeKilled, offendingKiller, 1, 1)
            )
        );

        var execution = await run.BaselineAsync(Concurrency);

        await Assert.That(WorkerFailureReason(execution)).Contains(offendingKiller);
        await Assert.That(execution.BaselineRuns()).IsEmpty();
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>発見がゼロ件の場合に空の名簿で成功扱いしないことの検査</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task Discovering_no_tests_fails_naming_the_searched_test_assembly()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered([]))
        );

        var execution = await run.BaselineAsync(Concurrency);

        await Assert.That(execution.Outcome.IsFailed(out var failed, out _)).IsTrue();
        var searched = failed.Failure is PipelineFailure.NoTestsFound { TestAssembly: var assembly }
            ? assembly
            : null;
        await Assert.That(searched).IsEqualTo(run.TestAssemblyPath);
        await Assert.That(execution.BaselineRuns()).IsEmpty();
        await Assert.That(execution.SurvivingProcesses).IsEmpty();
    }

    /// <summary>同数の別テストを返す worker による被覆の誤帰属の拒否</summary>
    [Test]
    public async Task An_unrequested_test_cannot_replace_a_missing_baseline_result()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered([IdOf(0)])),
            ($"baseline:{IdOf(0)}", new WorkerResponse.Baselined([Observation(1)], []))
        );
        var execution = await run.BaselineAsync(SingleLane);
        await Assert
            .That(
                execution.Outcome.IsFailed(out var failed, out _)
                    && failed.Failure is PipelineFailure.WorkerFailed
            )
            .IsTrue();
    }

    /// <summary>共有変異一件を review で計画したときに常駐 worker が流すテストの順と時間予算</summary>
    /// <param name="baseline">収集済みの基準観測</param>
    /// <returns>常駐 worker が流すテストの順とミリ秒単位の時間予算</returns>
    private static (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) SharedMutantResidentSlice(
        BaselineProfile baseline
    )
    {
        var mutant = new Mutant(
            new MutantId(SharedMutant),
            "op",
            Path.GetFullPath("subject.cs"),
            new SourceSpan(1, 1, 1, 6),
            "a + b",
            "a - b",
            false
        );
        var planned = MutantScheduler.Plan(
            [mutant],
            baseline,
            new ExecutionSettings(Concurrency, false, false, false, VerificationMode.Review),
            new Dictionary<MutantId, string>()
        );
        return planned.Plans.Single().Execution.ResidentSlice;
    }

    /// <summary>変異を被覆するテスト識別子の昇順の列の取得</summary>
    /// <param name="profile">収集済みの被覆と名簿</param>
    /// <param name="mutant">対象の変異連番</param>
    /// <returns>名簿から復元した被覆テストの識別子</returns>
    private static string[] CoveringIds(BaselineProfile profile, int mutant) =>
        profile
            .Coverage.CoveringTests(new MutantId(mutant))
            .Select(profile.Roster.Id)
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>static 初期化を引き起こしたテスト識別子の取得</summary>
    /// <param name="profile">収集済みの被覆と名簿</param>
    /// <param name="mutant">対象の変異連番</param>
    /// <returns>昇順のテスト識別子の列</returns>
    private static string[] TriggeringIds(BaselineProfile profile, int mutant) =>
        profile
            .Coverage.TriggeringTests(new MutantId(mutant))
            .Select(profile.Roster.Id)
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>worker として報告された収集失敗の理由の取得</summary>
    /// <param name="execution">基準観測の収集結果</param>
    /// <returns>worker の失敗理由またはそれ以外の結果での不在</returns>
    private static string? WorkerFailureReason(ScriptedBaseline execution) =>
        execution.Outcome.IsFailed(out var failed, out _)
        && failed.Failure is PipelineFailure.WorkerFailed { Reason: var reason }
            ? reason
            : null;
}
