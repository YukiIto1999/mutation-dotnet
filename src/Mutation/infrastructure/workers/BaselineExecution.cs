using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>baseline 実行による被覆とテスト素性の収集</summary>
public static partial class BaselineExecution
{
    /// <summary>一括対照または review の分担による基準観測</summary>
    /// <param name="launch">worker の起動情報</param>
    /// <param name="concurrency">review のテストごとの被覆観測に使える worker 数</param>
    /// <param name="attributeCoverage">テストごとの被覆を採る review の指定。偽なら分割しない一括対照</param>
    /// <param name="cancellation">取り消しの要求。要求を受けたら worker を止めて失敗として返す</param>
    /// <param name="originalOrder">元の DLL で発見した名簿。指定時はこの順序で要求し、不一致なら実行しない</param>
    /// <returns>全テストが成功したときの被覆とテストの素性。失敗したテストがあるか、観測できなければ理由</returns>
    public static async Task<Result<BaselineProfile, PipelineFailure>> RunAsync(
        WorkerLaunchPlan launch,
        int concurrency,
        bool attributeCoverage,
        CancellationToken cancellation,
        IReadOnlyList<string>? originalOrder = null
    )
    {
        var opened = await OpenAsync(launch, originalOrder, cancellation).ConfigureAwait(false);
        if (opened.IsFailed(out var openFailure, out var openedWorker))
        {
            return openFailure;
        }

        var (first, allIds, nativeRoster, excluded) = openedWorker;
        using var firstClient = first;
        if (
            originalOrder is not null
            && !allIds.SequenceEqual(originalOrder, StringComparer.Ordinal)
        )
        {
            if (!new HashSet<string>(allIds, StringComparer.Ordinal).SetEquals(originalOrder))
            {
                return Failure("original and inactive baseline test rosters differ");
            }
            allIds = originalOrder;
        }

        // 被覆は、元の成果物と同じ名簿を runner 自身の順で走らせられなければ、分担した worker で採る
        var collected = await (
            attributeCoverage && !nativeRoster
                ? ObserveShardsAsync(launch, firstClient, allIds, concurrency, cancellation)
                : CollectAsync(
                    launch,
                    firstClient,
                    new WorkerRequest.Baseline(allIds, attributeCoverage),
                    cancellation
                )
        ).ConfigureAwait(false);
        if (collected.IsFailed(out var failure, out var observed))
        {
            return failure;
        }

        var response = observed.Response;
        return BaselineFailure.Describe(response.Tests, launch.Original) is { } reason
            ? Failure(reason)
            : Result.Succeeded(
                BaselineMapping.Map(response.Tests, response.Ambient, response.BatchMs) with
                {
                    ExcludedTests = excluded,
                    HostPeakBytes = observed.PeakBytes,
                }
            );
    }

    /// <summary>一 shard の被覆収集。既存 worker がなければ起動して閉じる</summary>
    /// <param name="launch">基準実行の起動情報</param>
    /// <param name="existing">起動済みの worker。必要なら新規に起動するため不在</param>
    /// <param name="request">対象テストと被覆の帰属方法の指定</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>要求した全テストの観測。欠落や不正な応答では失敗</returns>
    private static async Task<Result<Collected, PipelineFailure>> CollectAsync(
        WorkerLaunchPlan launch,
        WorkerClient? existing,
        WorkerRequest.Baseline request,
        CancellationToken cancellation
    )
    {
        var client = existing ?? await StartCoverageWorkerAsync(launch).ConfigureAwait(false);

        try
        {
            if (
                existing is null
                && (await InitAsync(client, launch, cancellation).ConfigureAwait(false)).IsFailed(
                    out var initFailure,
                    out _
                )
            )
            {
                return initFailure;
            }

            var baseline = await client
                .SendAsync(request, TimeSpan.FromHours(2), cancellation)
                .ConfigureAwait(false);
            if (Accepted(request, baseline).IsFailed(out var rejection, out var baselined))
            {
                return rejection;
            }

            var peakBytes = client.MeasurePeak();
            var shutdown = await client
                .SendAsync(
                    new WorkerRequest.Shutdown(),
                    TimeSpan.FromSeconds(10),
                    CancellationToken.None
                )
                .ConfigureAwait(false);
            return shutdown.EvidenceFailure is { } evidenceFailure
                ? Failure(evidenceFailure)
                : Result.Succeeded(new Collected(baselined, peakBytes));
        }
        finally
        {
            if (existing is null)
            {
                client.Dispose();
            }
        }
    }

    /// <summary>要求した形の被覆か一括の所要時間を持ち、要求した各テストを一件ずつ含む基準応答</summary>
    /// <param name="request">要求した列と被覆の帰属方法</param>
    /// <param name="baseline">worker の応答</param>
    /// <returns>受け入れた応答。応答が無いか形が要求と違えば理由</returns>
    private static Result<WorkerResponse.Baselined, PipelineFailure> Accepted(
        WorkerRequest.Baseline request,
        WorkerExchange baseline
    )
    {
        if (baseline.Response is not WorkerResponse.Baselined baselined)
        {
            return Failure(
                baseline.EvidenceFailure
                    ?? (
                        baseline.Response is WorkerResponse.Failed(var error)
                            ? error
                            : "baseline に応答がない"
                    )
            );
        }

        if (request.AttributeCoverage == baselined.BatchMs is not null)
        {
            return Failure(
                request.AttributeCoverage
                    ? "baseline response did not provide the requested per-test coverage attribution"
                    : "baseline response did not provide the requested batch control"
            );
        }

        return MatchesRoster(request, baselined.Tests)
            ? Result.Succeeded(baselined)
            : Failure(
                "baseline results did not account for each requested test identity exactly once"
            );
    }

    /// <summary>基準応答が要求した各テストを一件ずつ含むことの照合</summary>
    /// <param name="request">要求した列</param>
    /// <param name="tests">観測した結果の列</param>
    /// <returns>対象の過不足がなく、名簿の全件を求めたのなら要求と同じ順なら真</returns>
    private static bool MatchesRoster(
        WorkerRequest.Baseline request,
        IReadOnlyList<WorkerTestResult> tests
    )
    {
        if (!request.Shard)
        {
            return tests
                .Select(test => test.Id)
                .SequenceEqual(request.TestIds, StringComparer.Ordinal);
        }

        var expected = new HashSet<string>(request.TestIds, StringComparer.Ordinal);
        return tests.Count == expected.Count && tests.All(test => expected.Remove(test.Id));
    }

    /// <summary>worker 失敗の case の構築</summary>
    private static Failed<PipelineFailure> Failure(string reason) =>
        Result.Failed<PipelineFailure>(new PipelineFailure.WorkerFailed(reason));

    /// <summary>worker 一つ、または分担した複数の worker での基準観測</summary>
    /// <param name="Response">要求した全テストの結果と被覆</param>
    /// <param name="PeakBytes">worker 一つの常駐メモリの最大。測れなければ不在</param>
    private sealed record Collected(WorkerResponse.Baselined Response, long? PeakBytes);
}
