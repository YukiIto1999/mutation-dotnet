using System.Diagnostics;
using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public static partial class BaselineExecution
{
    /// <summary>元の成果物の対照と同じ形の新規 worker での一括実行一回(対象はそこで発見した全テスト)</summary>
    /// <remarks>
    /// 一つの worker での起動・初期化・発見・一括実行・終了の指示
    /// 一括実行の応答だけに期限を掛けて期限を超えたら worker を止めて時間切れとする処理
    /// 起動情報が常駐メモリの上限を持てば上限を超えた worker も停止
    /// worker を開けない場合・テストを発見できない場合・応答が無い場合・発見したテストを一度ずつ記録していない応答の場合はテストの結果と言えないので異常な終わり方
    /// </remarks>
    /// <param name="launch">切替コードの無い assembly として読む起動情報</param>
    /// <param name="deadline">一括実行の応答を待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>native 実行と同じ形の観測</returns>
    internal static async Task<NativeTestRun> RunSuiteAsync(
        WorkerLaunchPlan launch,
        TimeSpan deadline,
        CancellationToken cancellation
    )
    {
        var watch = Stopwatch.StartNew();
        var opened = await OpenAsync(launch, null, cancellation).ConfigureAwait(false);
        if (opened.IsFailed(out var failure, out var ready))
        {
            return Ended(
                cancellation.IsCancellationRequested
                    ? new NativeTestCompletion.Cancelled()
                    : new NativeTestCompletion.Abnormal(
                        $"worker でテストを発見できない: {failure.Failure}"
                    ),
                watch
            );
        }

        using var client = ready.Client;
        var request = new WorkerRequest.Baseline(ready.Ids, AttributeCoverage: false);
        var exchange = await client
            .SendAsync(request, deadline, cancellation)
            .ConfigureAwait(false);
        if (cancellation.IsCancellationRequested)
        {
            return Ended(new NativeTestCompletion.Cancelled(), watch);
        }
        if (exchange.Overrun is { } overrun)
        {
            return Ended(Overran(overrun, deadline), watch);
        }
        if (
            exchange.Response is not WorkerResponse.Baselined baselined
            || exchange.EvidenceFailure is not null
        )
        {
            return Ended(Unanswered(exchange), watch);
        }
        if (!MatchesRoster(request, baselined.Tests))
        {
            return Ended(
                new NativeTestCompletion.Abnormal(
                    "一括実行の結果が要求した各テストを一度ずつ記録していない"
                ),
                watch
            );
        }

        var peakBytes = client.MeasurePeak();
        await client
            .SendAsync(
                new WorkerRequest.Shutdown(),
                TimeSpan.FromSeconds(10),
                CancellationToken.None
            )
            .ConfigureAwait(false);
        return Observed(baselined, peakBytes, watch);
    }

    /// <summary>応答の期限か常駐メモリの上限を超えて止めた一括実行の終わり方</summary>
    private static NativeTestCompletion Overran(Overrun overrun, TimeSpan deadline) =>
        overrun switch
        {
            Overrun.Deadline => new NativeTestCompletion.TimedOut(deadline.TotalSeconds),
            Overrun.Memory exceeded => new NativeTestCompletion.MemoryExceeded(exceeded.LimitBytes),
        };

    /// <summary>
    /// テストの結果と言える応答の無い一括実行の終わり方
    /// 優先するのは証跡を保存できなかった理由
    /// </summary>
    private static NativeTestCompletion.Abnormal Unanswered(WorkerExchange exchange) =>
        new(
            exchange.EvidenceFailure
                ?? (
                    exchange.Response is WorkerResponse.Failed(var error)
                        ? error
                        : "一括実行に応答がない"
                )
        );

    /// <summary>発見した各テストを一度ずつ記録した一括実行の観測(一件でも失敗すれば失敗の終わり方)</summary>
    private static NativeTestRun Observed(
        WorkerResponse.Baselined baselined,
        long? peakBytes,
        Stopwatch watch
    )
    {
        var results = baselined
            .Tests.Select(test => new NativeTestResult(
                test.Id,
                test.Name,
                Outcome(test.Status),
                test.Status
            ))
            .ToArray();
        NativeTestCompletion completion = results.Any(result =>
            result.Outcome == NativeTestOutcome.Failed
        )
            ? new NativeTestCompletion.TestsFailed(1)
            : new NativeTestCompletion.Passed();
        return new NativeTestRun(
            completion,
            results,
            null,
            [],
            null,
            "",
            baselined.BatchMs ?? watch.Elapsed.TotalMilliseconds
        )
        {
            PeakBytes = peakBytes,
        };
    }

    /// <summary>worker の状態名から native の結末の分類への写像</summary>
    private static NativeTestOutcome Outcome(string status) =>
        status switch
        {
            WorkerContract.StatusPassed => NativeTestOutcome.Passed,
            WorkerContract.StatusFailed => NativeTestOutcome.Failed,
            WorkerContract.StatusSkipped => NativeTestOutcome.Skipped,
            _ => NativeTestOutcome.Abnormal,
        };

    /// <summary>テストの結果を持たない終わり方の観測</summary>
    private static NativeTestRun Ended(NativeTestCompletion completion, Stopwatch watch) =>
        new(completion, [], null, [], null, "", watch.Elapsed.TotalMilliseconds);
}
