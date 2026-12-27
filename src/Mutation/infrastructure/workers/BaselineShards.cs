using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

public static partial class BaselineExecution
{
    /// <summary>review の実行選択に使うテストごとの被覆の分担観測</summary>
    /// <param name="launch">基準実行の起動情報</param>
    /// <param name="firstClient">名簿を発見した worker</param>
    /// <param name="allIds">観測する名簿</param>
    /// <param name="concurrency">使える worker 数</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>発見順に戻したテスト観測と被覆</returns>
    private static async Task<Result<Collected, PipelineFailure>> ObserveShardsAsync(
        WorkerLaunchPlan launch,
        WorkerClient firstClient,
        IReadOnlyList<string> allIds,
        int concurrency,
        CancellationToken cancellation
    )
    {
        var lanes = Math.Clamp(concurrency, 1, Math.Max(1, allIds.Count / 8));
        var shards = Shard(allIds, lanes);
        var collections = await Task.WhenAll(
                shards.Select(
                    (shard, index) =>
                        CollectAsync(
                            launch,
                            index == 0 ? firstClient : null,
                            new WorkerRequest.Baseline(shard, AttributeCoverage: true),
                            cancellation
                        )
                )
            )
            .ConfigureAwait(false);
        var responses = new List<WorkerResponse.Baselined>(collections.Length);
        long? peakBytes = null;
        foreach (var collection in collections)
        {
            if (collection.IsFailed(out var failure, out var collected))
            {
                return failure;
            }

            responses.Add(collected.Response);
            peakBytes = MemoryJudgement.Peak(peakBytes, collected.PeakBytes);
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

        return Result.Succeeded(
            new Collected(
                new WorkerResponse.Baselined(
                    observed,
                    responses.SelectMany(r => r.Ambient).ToArray()
                )
                {
                    SessionMs = responses.All(r => r.SessionMs.HasValue)
                        ? responses.Sum(r => r.SessionMs)
                        : null,
                },
                peakBytes
            )
        );
    }

    /// <summary>テストの一意識別子の lane 数への輪番分割</summary>
    private static IReadOnlyList<string>[] Shard(IReadOnlyList<string> ids, int lanes) =>
        ids.Select((id, index) => (id, index))
            .GroupBy(pair => pair.index % lanes)
            .Select(group => (IReadOnlyList<string>)group.Select(pair => pair.id).ToArray())
            .ToArray();
}
