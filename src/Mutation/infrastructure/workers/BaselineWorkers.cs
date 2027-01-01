using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

public static partial class BaselineExecution
{
    /// <summary>元の worker は発見だけに使いテストの実行前に閉じる手順</summary>
    internal static async Task<Result<DiscoveredRoster, PipelineFailure>> DiscoverAsync(
        WorkerLaunchPlan launch,
        CancellationToken cancellation
    )
    {
        var opened = await OpenAsync(launch, null, cancellation).ConfigureAwait(false);
        if (opened.IsFailed(out var failure, out var ready))
            return failure;
        using var client = ready.Client;
        var shutdown = await client
            .SendAsync(new WorkerRequest.Shutdown(), TimeSpan.FromSeconds(10), cancellation)
            .ConfigureAwait(false);
        return shutdown.EvidenceFailure is { } reason
            ? Failure(reason)
            : Result.Succeeded(new DiscoveredRoster(ready.Ids, ready.Excluded));
    }

    /// <summary>対照の名簿を実行時に照合できないホストでの事前発見を伴う起動</summary>
    /// <remarks>名簿を照合できるホストは trait の除外の条件を受けていないので除いた件数は 0</remarks>
    private static async Task<
        Result<
            (WorkerClient Client, IReadOnlyList<string> Ids, bool NativeRoster, int Excluded),
            PipelineFailure
        >
    > OpenAsync(
        WorkerLaunchPlan launch,
        IReadOnlyList<string>? originalOrder,
        CancellationToken cancellation
    )
    {
        var client = await StartCoverageWorkerAsync(launch).ConfigureAwait(false);

        var init = await InitAsync(client, launch, cancellation).ConfigureAwait(false);
        if (init.IsFailed(out var initFailure, out var capability))
        {
            client.Dispose();
            return initFailure;
        }
        if (originalOrder is not null && capability.SupportsUnfilteredRoster)
        {
            return Result.Succeeded((client, originalOrder, true, 0));
        }

        var discovered = await client
            .SendAsync(new WorkerRequest.Discover(), TimeSpan.FromMinutes(5), cancellation)
            .ConfigureAwait(false);
        if (discovered.Response is WorkerResponse.Discovered { TestIds.Count: > 0 } listed)
        {
            if (
                listed.TestIds.Any(string.IsNullOrWhiteSpace)
                || new HashSet<string>(listed.TestIds, StringComparer.Ordinal).Count
                    != listed.TestIds.Count
            )
            {
                client.Dispose();
                return Failure("discovery returned empty or duplicate test identities");
            }

            return Result.Succeeded(
                (client, listed.TestIds, capability.SupportsUnfilteredRoster, listed.Excluded)
            );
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

    /// <summary>被覆収集モードの worker の起動</summary>
    /// <param name="launch">被覆を観測するテスト実行体の起動情報</param>
    /// <returns>被覆収集モードで起動済みの worker</returns>
    private static ValueTask<WorkerClient> StartCoverageWorkerAsync(WorkerLaunchPlan launch) =>
        WorkerClient.StartAsync(
            launch,
            WorkerRequests.Environment(launch, InjectionContract.CoverageInstruction)
        );

    /// <summary>ホストが全件対照の方式を通知する初期化(対象は被覆収集モードで起動した worker)</summary>
    private static async Task<Result<WorkerResponse.Opened, PipelineFailure>> InitAsync(
        WorkerClient client,
        WorkerLaunchPlan launch,
        CancellationToken cancellation
    )
    {
        var init = await client
            .SendAsync(
                WorkerRequests.Init(launch, InjectionContract.CoverageInstruction),
                TimeSpan.FromMinutes(2),
                cancellation
            )
            .ConfigureAwait(false);
        return init.Response switch
        {
            _ when init.EvidenceFailure is { } evidenceFailure => Failure(evidenceFailure),
            WorkerResponse.Opened opened => Result.Succeeded(opened),
            WorkerResponse.Failed(var error) => Failure(error),
            _ => Failure("init に応答がない"),
        };
    }
}
