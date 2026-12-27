using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>差し替えた成果物の全テストを worker の一括実行一回で走らせた観測を、native 実行と同じ結末へ写す検査</summary>
/// <remarks>台本の worker が発見と一括実行に答える。結末は差し替えの判定がそのまま読む</remarks>
public sealed class BaselineSuiteFacts
{
    /// <summary>台本の worker が発見する名簿</summary>
    private static readonly string[] Roster = ["Calc.A", "Calc.B", "Calc.C"];

    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    private const double BudgetMs = 30_000;

    /// <summary>台本が一括実行の所要時間として返す値</summary>
    private const double BatchMs = 42;

    /// <summary>失敗したテストが一つでもあればテストの失敗で終わり、テストごとの結末と一括実行の所要時間を保つこと</summary>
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

    /// <summary>テストを発見できない、一括実行が失敗を返す、発見した各テストを一度ずつ記録しない応答は、テストの結果と見なさず理由付きの異常な終わり方にすること</summary>
    /// <param name="answer">台本の worker の答え方</param>
    /// <param name="reason">理由に含まれるべき worker の言葉。問わなければ空</param>
    /// <returns>worker の一括実行を含む非同期検査</returns>
    [Test]
    [Arguments("discover-failed", "no test host")]
    [Arguments("batch-failed", "host crashed")]
    [Arguments("wrong-response", "一括実行に応答がない")]
    [Arguments("missing", "")]
    [Arguments("duplicated", "")]
    public async Task Answers_that_do_not_account_for_every_test_end_abnormally(
        string answer,
        string reason
    )
    {
        using var run = new ScriptedWorkerRun(Script(answer));

        var suite = await new WorkerRuns(run.Launch.Host).RunSuiteAsync(
            run.Launch,
            BudgetMs,
            CancellationToken.None
        );

        var detail = suite.Completion is NativeTestCompletion.Abnormal(var text) ? text : null;
        await Assert.That(detail).IsNotNullOrEmpty();
        await Assert.That(detail!).Contains(reason);
        await Assert.That(suite.Results).IsEmpty();
    }

    /// <summary>結果を観測できなかったテストは生存の根拠にならず、報告に worker の状態名を残すこと</summary>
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

    /// <summary>取り消し済みの要求は失敗でなく取り消しとして終わること</summary>
    /// <returns>worker の起動を含む非同期検査</returns>
    [Test]
    public async Task A_cancelled_suite_ends_as_cancelled_rather_than_abnormal()
    {
        using var run = new ScriptedWorkerRun(Discovered, Batch(Roster));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var suite = await new WorkerRuns(run.Launch.Host).RunSuiteAsync(
            run.Launch,
            BudgetMs,
            cancellation.Token
        );

        await Assert.That(suite.Completion).IsTypeOf<NativeTestCompletion.Cancelled>();
        await Assert.That(suite.Results).IsEmpty();
    }

    /// <summary>期限までに一括実行が答えなければ、異常でなく時間切れとして終わること</summary>
    /// <returns>台本の時計で期限を尽くす非同期検査</returns>
    [Test]
    public async Task A_suite_that_never_answers_ends_as_timed_out()
    {
        using var run = ScriptedWorkerRun.WithScriptedTiming(
            new Dictionary<string, int>
            {
                [ScriptedWorkerRun.BatchBaselineKey] = ScriptedWorkerRun.NeverAnswers,
            },
            RunDeadlines.Standard,
            Discovered,
            Batch(Roster)
        );

        var suite = await new WorkerRuns(run.Launch.Host).RunSuiteAsync(
            run.Launch,
            BudgetMs,
            CancellationToken.None
        );

        await Assert.That(suite.Completion).IsTypeOf<NativeTestCompletion.TimedOut>();
        await Assert.That(suite.Results).IsEmpty();
    }

    /// <summary>完走した一括実行は常駐メモリの最大を伴い、起動情報の上限を超えた一括実行は、異常でなくその上限の超過として終わること</summary>
    /// <param name="bloated">一括実行の間に上限を超えるか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_suite_reports_its_peak_or_the_memory_limit_it_exceeded(bool bloated)
    {
        const long limit = 100;
        var resident = bloated ? limit + 1 : limit;
        using var run = ScriptedWorkerRun.WithScriptedMemory(
            limit,
            call => call.Request == WorkerCall.BaselineRequest ? resident : 1,
            bloated ? [ScriptedWorkerRun.BatchBaselineKey] : [],
            Discovered,
            Batch(Roster)
        );

        var suite = await new WorkerRuns(run.Launch.Host).RunSuiteAsync(
            run.Launch,
            BudgetMs,
            CancellationToken.None
        );

        await Assert
            .That(suite.Completion)
            .IsEqualTo(
                bloated
                    ? new NativeTestCompletion.MemoryExceeded(limit)
                    : new NativeTestCompletion.Passed()
            );
        await Assert.That(suite.PeakBytes).IsEqualTo(bloated ? null : limit);
    }

    /// <summary>名簿を発見する答え</summary>
    private static (string Key, WorkerResponse Answer) Discovered =>
        ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(Roster));

    /// <summary>与えた識別子の順に全テストの成功を返す一括実行の答え</summary>
    /// <param name="ids">結果に並べる識別子</param>
    /// <returns>台本の一件</returns>
    private static (string Key, WorkerResponse Answer) Batch(params string[] ids) =>
        (
            ScriptedWorkerRun.BatchBaselineKey,
            new WorkerResponse.Baselined(
                [.. ids.Select(id => Observed(id, WorkerContract.StatusPassed))],
                [],
                BatchMs
            )
        );

    /// <summary>答え方の名前に対する台本</summary>
    /// <param name="answer">答え方の名前</param>
    /// <returns>発見と一括実行の台本</returns>
    private static (string Key, WorkerResponse Answer)[] Script(string answer) =>
        answer switch
        {
            "discover-failed" =>
            [
                ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Failed("no test host")),
            ],
            "batch-failed" =>
            [
                Discovered,
                (ScriptedWorkerRun.BatchBaselineKey, new WorkerResponse.Failed("host crashed")),
            ],
            "wrong-response" =>
            [
                Discovered,
                (ScriptedWorkerRun.BatchBaselineKey, new WorkerResponse.Done()),
            ],
            "missing" => [Discovered, Batch(Roster[0], Roster[1])],
            _ => [Discovered, Batch(Roster[0], Roster[1], Roster[1])],
        };

    /// <summary>worker が返す一テストの観測</summary>
    /// <param name="id">テストの識別子</param>
    /// <param name="status">状態名</param>
    /// <returns>被覆を持たない一括実行の観測</returns>
    private static WorkerTestResult Observed(string id, string status) =>
        new(id, id, 1, status, [], 0, []);
}
