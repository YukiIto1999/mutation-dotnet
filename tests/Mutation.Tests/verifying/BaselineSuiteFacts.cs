using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.BatchSuiteScript;

namespace Mutation.Tests;

/// <summary>差し替えた成果物の全テストを worker の一括実行一回で走らせた観測を native 実行と同じ結末へ写す検査</summary>
/// <remarks>
/// 発見と一括実行に答える台本の worker
/// 差し替えの判定がそのまま読む結末
/// </remarks>
public sealed class BaselineSuiteFacts
{
    /// <summary>失敗したテストが一つでもあればテストの失敗で終わりテストごとの結末と一括実行の所要時間を保つこと</summary>
    /// <param name="statuses">名簿の順に worker が返す状態名</param>
    /// <param name="completion">期待する結末の種類</param>
    /// <param name="outcomes">名簿の順に期待するテストごとの結末</param>
    /// <returns>worker の一括実行を含む非同期検査</returns>
    [Test]
    [Arguments(
        "passed,passed,skipped",
        nameof(NativeTestCompletion.Passed),
        "Passed,Passed,Skipped"
    )]
    [Arguments(
        "passed,failed,passed",
        nameof(NativeTestCompletion.TestsFailed),
        "Passed,Failed,Passed"
    )]
    [Arguments(
        "skipped,passed,failed",
        nameof(NativeTestCompletion.TestsFailed),
        "Skipped,Passed,Failed"
    )]
    public async Task A_failed_test_ends_the_suite_as_failed_and_each_result_keeps_its_outcome(
        string statuses,
        string completion,
        string outcomes
    )
    {
        var observed = statuses
            .Split(',')
            .Select((status, position) => Observed(Roster[position], status))
            .ToArray();
        using var run = new ScriptedWorkerRun(
            Discovered,
            (
                ScriptedWorkerRun.BatchBaselineKey,
                new WorkerResponse.Baselined(observed, [], BatchMs)
            )
        );

        var suite = await new WorkerRuns(run.Launch.Host).RunSuiteAsync(
            run.Launch,
            BudgetMs,
            CancellationToken.None
        );

        await Assert.That(suite.Completion.GetType().Name).IsEqualTo(completion);
        await Assert
            .That(string.Join(',', suite.Results.Select(result => result.TestId)))
            .IsEqualTo(string.Join(',', Roster));
        await Assert
            .That(string.Join(',', suite.Results.Select(result => result.Outcome)))
            .IsEqualTo(outcomes);
        await Assert
            .That(string.Join(',', suite.Results.Select(result => result.RawOutcome)))
            .IsEqualTo(statuses);
        await Assert.That(suite.ElapsedMs).IsEqualTo(BatchMs);
    }

    /// <summary>結果を観測できなかったテストは生存の根拠にならず報告に worker の状態名を残すこと</summary>
    [Test]
    public async Task A_test_without_an_observed_result_cannot_establish_survival()
    {
        var passed = Roster.Select(id => Observed(id, WorkerContract.StatusPassed)).ToArray();
        var original = passed
            .Select(test => new NativeTestResult(
                test.Id,
                test.Name,
                NativeTestOutcome.Passed,
                WorkerContract.StatusPassed
            ))
            .ToArray();
        passed[1] = passed[1] with { Status = WorkerContract.StatusNotRun };
        using var run = new ScriptedWorkerRun(
            Discovered,
            (ScriptedWorkerRun.BatchBaselineKey, new WorkerResponse.Baselined(passed, [], BatchMs))
        );

        var suite = await new WorkerRuns(run.Launch.Host).RunSuiteAsync(
            run.Launch,
            BudgetMs,
            CancellationToken.None
        );
        var baseline = suite with
        {
            Completion = new NativeTestCompletion.Passed(),
            Results = original,
        };

        await Assert.That(suite.Results[1].Outcome).IsEqualTo(NativeTestOutcome.Abnormal);
        await Assert.That(suite.Results[1].RawOutcome).IsEqualTo(WorkerContract.StatusNotRun);
        await Assert
            .That(ReferenceJudgement.Judge(baseline, suite, null))
            .IsTypeOf<ReferenceVerdict.Unjudged>();
    }
}
