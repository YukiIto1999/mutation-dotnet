using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.BatchSuiteScript;

namespace Mutation.Tests;

/// <summary>差し替えた成果物の一括実行がテストの結果を揃えずに終わったときの終わり方の検査</summary>
/// <remarks>
/// 発見と一括実行に答える台本の worker
/// 差し替えの判定がそのまま読む結末
/// </remarks>
public sealed class BaselineSuiteEndingFacts
{
    /// <summary>テストを発見できない応答・一括実行が失敗を返す応答・発見した各テストを一度ずつ記録しない応答はテストの結果と見なさず理由付きの異常な終わり方にすること</summary>
    /// <param name="answer">台本の worker の答え方</param>
    /// <param name="reason">理由に含まれるべき worker の言葉(問わなければ空)</param>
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

    /// <summary>期限までに一括実行が答えなければ異常でなく時間切れとして終わること</summary>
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

    /// <summary>完走した一括実行は常駐メモリの最大を伴い起動情報の上限を超えた一括実行は異常でなくその上限の超過として終わること</summary>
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
}
