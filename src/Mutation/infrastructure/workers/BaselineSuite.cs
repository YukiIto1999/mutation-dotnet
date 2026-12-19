using System.Diagnostics;
using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public static partial class BaselineExecution
{
    /// <summary>元の成果物の対照と同じ形の新規 worker での、全名簿の一括実行一回</summary>
    /// <remarks>
    /// 起動、初期化、一括実行、終了の指示を一つの worker で行う。一括実行の応答だけに期限を掛け、超えたら worker を止めて時間切れとする。
    /// worker を開けない、応答が無い、名簿を一度ずつ記録しない応答は、テストの結果と言えないので異常な終わり方にする
    /// </remarks>
    /// <param name="launch">切替コードの無い assembly として読む起動情報</param>
    /// <param name="ids">要求の順の名簿</param>
    /// <param name="deadline">一括実行の応答を待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>native 実行と同じ形の観測</returns>
    internal static async Task<NativeTestRun> RunSuiteAsync(
        WorkerLaunchPlan launch, IReadOnlyList<string> ids, TimeSpan deadline, CancellationToken cancellation)
    {
        var watch = Stopwatch.StartNew();
        using var client = await StartCoverageWorkerAsync(launch).ConfigureAwait(false);
        var init = await InitAsync(client, launch, cancellation).ConfigureAwait(false);
        if (init.IsFailed(out var initFailure, out _))
        {
            return Ended(cancellation.IsCancellationRequested ? new NativeTestCompletion.Cancelled()
                : new NativeTestCompletion.Abnormal($"worker を開けない: {initFailure.Failure}"), [], watch);
        }

        var request = new WorkerRequest.Baseline(ids, AttributeCoverage: false) { RequireFullRoster = true };
        var exchange = await client.SendAsync(request, deadline, cancellation).ConfigureAwait(false);
        if (cancellation.IsCancellationRequested)
        {
            return Ended(new NativeTestCompletion.Cancelled(), [], watch);
        }
        if (exchange.DeadlineExpired)
        {
            return Ended(new NativeTestCompletion.TimedOut(deadline.TotalSeconds), [], watch);
        }
        if (exchange.Response is not WorkerResponse.Baselined baselined || exchange.EvidenceFailure is not null)
        {
            return Ended(new NativeTestCompletion.Abnormal(exchange.EvidenceFailure
                ?? (exchange.Response is WorkerResponse.Failed(var error) ? error : "一括実行に応答がない")), [], watch);
        }
        if (!MatchesRoster(request, baselined.Tests))
        {
            return Ended(new NativeTestCompletion.Abnormal("一括実行の結果が要求した各テストを一度ずつ記録していない"), [], watch);
        }

        await client.SendAsync(new WorkerRequest.Shutdown(), TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
        var results = baselined.Tests.Select(test => new NativeTestResult(test.Id, test.Name, Outcome(test.Status ?? ""), test.Status ?? "")).ToArray();
        NativeTestCompletion completion = results.Any(result => result.Outcome == NativeTestOutcome.Failed)
            ? new NativeTestCompletion.TestsFailed(1) : new NativeTestCompletion.Passed();
        return new NativeTestRun(completion, results, null, [], null, "", baselined.BatchMs ?? watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>worker の状態名から native の結末の分類への写像</summary>
    private static NativeTestOutcome Outcome(string status) => status switch
    {
        WorkerContract.StatusPassed => NativeTestOutcome.Passed,
        WorkerContract.StatusFailed => NativeTestOutcome.Failed,
        WorkerContract.StatusSkipped => NativeTestOutcome.Skipped,
        _ => NativeTestOutcome.Abnormal,
    };

    /// <summary>テストの結果を持たない終わり方の観測</summary>
    private static NativeTestRun Ended(NativeTestCompletion completion, IReadOnlyList<NativeTestResult> results, Stopwatch watch) =>
        new(completion, results, null, [], null, "", watch.Elapsed.TotalMilliseconds);
}
