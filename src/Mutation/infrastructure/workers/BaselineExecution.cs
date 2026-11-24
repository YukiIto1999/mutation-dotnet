
using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>baseline 実行による被覆とテスト素性の収集</summary>
public static class BaselineExecution
{
    /// <summary>一括対照または review の分担による基準観測</summary>
    /// <param name="launch">worker の起動情報</param>
    /// <param name="concurrency">review のテストごとの被覆観測に使える worker 数</param>
    /// <param name="attributeCoverage">テストごとの被覆を採る review の指定。偽なら分割しない一括対照</param>
    /// <param name="cancellation">取り消しの要求。要求を受けたら worker を止めて失敗として返す</param>
    /// <param name="originalOrder">元の DLL で発見した名簿。指定時はこの順序で要求し、不一致なら実行しない</param>
    /// <returns>成功なら被覆とテストの素性、失敗なら理由</returns>
    public static async Task<Result<BaselineProfile, PipelineFailure>> RunAsync(
        WorkerLaunchPlan launch,
        int concurrency,
        bool attributeCoverage,
        CancellationToken cancellation,
        IReadOnlyList<string>? originalOrder = null
    )
    {
        var opened = await OpenAsync(launch, cancellation).ConfigureAwait(false);
        if (opened.IsFailed(out var openFailure, out var openedWorker))
        {
            return openFailure;
        }

        var (first, allIds) = openedWorker;
        using var firstClient = first;
        if (originalOrder is not null && !allIds.SequenceEqual(originalOrder, StringComparer.Ordinal))
        {
            if (!new HashSet<string>(allIds, StringComparer.Ordinal).SetEquals(originalOrder))
            {
                return Failure("original and inactive baseline test rosters differ");
            }
            allIds = originalOrder;
        }

        return attributeCoverage
            ? await RunShardedAsync(launch, firstClient, allIds, concurrency, cancellation).ConfigureAwait(false)
            : await RunBatchAsync(launch, firstClient, allIds, cancellation).ConfigureAwait(false);
    }

    /// <summary>要求全体を fixture の寿命を保つ一回の対照で観測</summary>
    /// <param name="launch">対照の起動情報</param>
    /// <param name="client">名簿を発見した worker</param>
    /// <param name="ids">一括実行を求める名簿</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>一括実行での観測。テストへの被覆の帰属を含まない</returns>
    private static async Task<Result<BaselineProfile, PipelineFailure>> RunBatchAsync(
        WorkerLaunchPlan launch, WorkerClient client, IReadOnlyList<string> ids, CancellationToken cancellation)
    {
        var request = new WorkerRequest.Baseline(ids, AttributeCoverage: false) { CheckIndependence = !launch.Original };
        var collected = await CollectAsync(launch, client, request, cancellation)
            .ConfigureAwait(false);
        if (collected.IsFailed(out var failure, out var batch))
        {
            return failure;
        }

        if (batch.BatchMs is not { } batchMs || !double.IsFinite(batchMs) || batchMs < 0
            || (batch.IndependenceFingerprint is not null && !request.CheckIndependence)
            || batch.Tests.Any(test => test.Passed != (test.Status == WorkerContract.StatusPassed)
                || (batch.IndependenceFingerprint is null && (test.Hits.Count != 0 || test.StaticHits is { Count: > 0 } || test.ProbeCount != 0))))
        {
            return Failure("baseline response did not provide valid batch control evidence");
        }

        return Result.Succeeded(BaselineMapping.Map(batch.Tests, batch.Ambient, batchMs, batch.IndependenceFingerprint));
    }

    /// <summary>review の実行選択に使うテストごとの被覆の分担観測</summary>
    /// <param name="launch">基準実行の起動情報</param>
    /// <param name="firstClient">名簿を発見した worker</param>
    /// <param name="allIds">観測する名簿</param>
    /// <param name="concurrency">使える worker 数</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>発見順に戻したテスト観測と被覆</returns>
    private static async Task<Result<BaselineProfile, PipelineFailure>> RunShardedAsync(
        WorkerLaunchPlan launch, WorkerClient firstClient, IReadOnlyList<string> allIds, int concurrency, CancellationToken cancellation)
    {
        var lanes = Math.Clamp(concurrency, 1, Math.Max(1, allIds.Count / 8));
        var shards = Shard(allIds, lanes);
        var collections = await Task.WhenAll(
                shards.Select((shard, index) => CollectAsync(
                    launch, index == 0 ? firstClient : null, new WorkerRequest.Baseline(shard, AttributeCoverage: true), cancellation))
            )
            .ConfigureAwait(false);
        var responses = new List<WorkerResponse.Baselined>(collections.Length);
        foreach (var collection in collections)
        {
            if (collection.IsFailed(out var failure, out var baselined))
            {
                return failure;
            }

            responses.Add(baselined);
        }

        var observed = new WorkerTestResult[allIds.Count];
        for (var lane = 0; lane < responses.Count; lane++)
        {
            var tests = responses[lane].Tests;
            var shard = shards[lane];
            var byId = tests.ToDictionary(test => test.Id, StringComparer.Ordinal);
            for (var i = 0; i < shard.Count; i++)
            {
                observed[lane + i * lanes] = byId[shard[i]];
            }
        }

        var ambient = responses.SelectMany(r => r.Ambient).ToArray();
        return Result.Succeeded(BaselineMapping.Map(observed, ambient));
    }

    /// <summary>先頭 worker の起動と全テストの一意識別子の発見</summary>
    private static async Task<Result<(WorkerClient, IReadOnlyList<string>), PipelineFailure>> OpenAsync(
        WorkerLaunchPlan launch,
        CancellationToken cancellation
    )
    {
        var client = StartCoverageWorker(launch);

        var init = await InitAsync(client, launch, cancellation).ConfigureAwait(false);
        if (init is not null)
        {
            client.Dispose();
            return Result.Failed<PipelineFailure>(init);
        }

        var discovered = await client
            .SendAsync(new WorkerRequest.Discover(), TimeSpan.FromMinutes(5), cancellation)
            .ConfigureAwait(false);
        if (discovered.Response is WorkerResponse.Discovered { TestIds.Count: > 0 } listed)
        {
            if (listed.TestIds.Any(string.IsNullOrWhiteSpace) ||
                new HashSet<string>(listed.TestIds, StringComparer.Ordinal).Count != listed.TestIds.Count)
            {
                client.Dispose();
                return Failure("discovery returned empty or duplicate test identities");
            }

            return Result.Succeeded<(WorkerClient, IReadOnlyList<string>)>((client, listed.TestIds));
        }

        client.Dispose();
        return discovered.Response switch
        {
            _ when discovered.EvidenceFailure is { } evidenceFailure => Failure(evidenceFailure),
            WorkerResponse.Discovered => Result.Failed<PipelineFailure>(
                new PipelineFailure.NoTestsFound(launch.TestAssemblyPath)
            ),
            WorkerResponse.Failed(var error) => Failure(error),
            _ => Failure($"discover に対する応答が不正: {discovered.Response}"),
        };
    }

    /// <summary>一 shard の被覆収集。既存 worker がなければ起動して閉じる</summary>
    /// <param name="launch">基準実行の起動情報</param>
    /// <param name="existing">起動済みの worker。必要なら新規に起動するため不在</param>
    /// <param name="request">対象テストと被覆の帰属方法の指定</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>要求した全テストの観測。欠落や不正な応答では失敗</returns>
    private static async Task<Result<WorkerResponse.Baselined, PipelineFailure>> CollectAsync(
        WorkerLaunchPlan launch,
        WorkerClient? existing,
        WorkerRequest.Baseline request,
        CancellationToken cancellation
    )
    {
        var client = existing ?? StartCoverageWorker(launch);

        try
        {
            if (existing is null && await InitAsync(client, launch, cancellation).ConfigureAwait(false) is { } initFailure)
            {
                return Result.Failed<PipelineFailure>(initFailure);
            }

            var baseline = await client
                .SendAsync(request, TimeSpan.FromHours(2), cancellation)
                .ConfigureAwait(false);
            if (baseline.Response is not WorkerResponse.Baselined baselined)
            {
                return Failure(baseline.EvidenceFailure
                    ?? (baseline.Response is WorkerResponse.Failed(var error) ? error : "baseline に応答がない"));
            }

            if (request.AttributeCoverage && baselined.BatchMs is not null)
            {
                return Failure("baseline response did not provide the requested per-test coverage attribution");
            }

            if (!MatchesRoster(request, baselined.Tests))
            {
                return Failure("baseline results did not account for each requested test identity exactly once");
            }

            var shutdown = await client.SendAsync(new WorkerRequest.Shutdown(), TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
            return shutdown.EvidenceFailure is { } evidenceFailure ? Failure(evidenceFailure) : Result.Succeeded(baselined);
        }
        finally
        {
            if (existing is null)
            {
                client.Dispose();
            }
        }
    }

    /// <summary>基準応答が要求した各テストを一件ずつ含むことの照合</summary>
    /// <param name="request">要求した列。一括対照では要求順も維持</param>
    /// <param name="tests">観測した結果の列</param>
    /// <returns>対象の過不足がなく一括対照では要求と同じ列なら真</returns>
    private static bool MatchesRoster(WorkerRequest.Baseline request, IReadOnlyList<WorkerTestResult> tests)
    {
        if (!request.AttributeCoverage)
        {
            return tests.Select(test => test.Id).SequenceEqual(request.TestIds, StringComparer.Ordinal);
        }

        var expected = new HashSet<string>(request.TestIds, StringComparer.Ordinal);
        return tests.Count == expected.Count && tests.All(test => expected.Remove(test.Id));
    }

    /// <summary>被覆収集モードの worker の起動</summary>
    /// <param name="launch">被覆を観測するテスト実行体の起動情報</param>
    /// <returns>被覆収集モードで起動済みの worker</returns>
    private static WorkerClient StartCoverageWorker(WorkerLaunchPlan launch) =>
        WorkerClient.Start(
            launch.Host,
            launch.ResultsDirectory,
            new Dictionary<string, string> { [InjectionContract.CoverageEnvironmentVariable] = "1" }
        );

    /// <summary>init 指示の送信。成功なら不在、失敗なら理由</summary>
    private static async Task<PipelineFailure?> InitAsync(WorkerClient client, WorkerLaunchPlan launch, CancellationToken cancellation)
    {
        var init = await client.SendAsync(WorkerRequests.Init(launch), TimeSpan.FromMinutes(2), cancellation).ConfigureAwait(false);
        return init.Response switch
        {
            _ when init.EvidenceFailure is { } evidenceFailure => new PipelineFailure.WorkerFailed(evidenceFailure),
            WorkerResponse.Opened => null,
            WorkerResponse.Failed(var error) => new PipelineFailure.WorkerFailed(error),
            _ => new PipelineFailure.WorkerFailed("init に応答がない"),
        };
    }

    /// <summary>worker 失敗の case の構築</summary>
    private static Failed<PipelineFailure> Failure(string reason) =>
        Result.Failed<PipelineFailure>(new PipelineFailure.WorkerFailed(reason));

    /// <summary>テストの一意識別子の lane 数への輪番分割</summary>
    private static IReadOnlyList<string>[] Shard(IReadOnlyList<string> ids, int lanes) =>
        ids.Select((id, index) => (id, index))
            .GroupBy(pair => pair.index % lanes)
            .Select(group => (IReadOnlyList<string>)group.Select(pair => pair.id).ToArray())
            .ToArray();
}
