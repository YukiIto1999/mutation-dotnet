using System.Diagnostics;
using Mutation.Protocol;

namespace Mutation.Worker;

public sealed partial class PlatformTestHost
{
    /// <inheritdoc />
    public WorkerResponse Baseline(WorkerRequest.Baseline request)
    {
        var testIds = request.TestIds;
        if (!request.Shard && NativeBaseline(request) is { } full)
            return full;

        var byId = Index().ById;
        if (!request.Shard && byId.Count != testIds.Count)
        {
            return new WorkerResponse.Failed(
                "inactive test roster differs from the original baseline"
            );
        }
        if (Refusal(testIds, byId) is { } refusal)
        {
            return refusal;
        }

        if (!request.AttributeCoverage)
        {
            return FullBaseline(testIds, testIds.Select(id => byId[id]).ToArray());
        }

        if (
            testIds.Count > 1
            && accessor.ObserveHits is { } observe
            && nativeRoster?.BindOwner() is { } owner
        )
        {
            return ContextBaseline(testIds, byId, observe, owner);
        }

        accessor.StartCoverage();
        var ledger = new BaselineLedger(
            accessor,
            testIds,
            id => byId[id].DisplayName,
            attributeCoverage: true
        );
        AttributeBaseline(testIds, byId, ledger);
        ledger.Finish();
        accessor.Activate(-1, long.MaxValue);
        return ledger.Response();
    }

    /// <summary>選別前の名簿を同じ実行内で照合できる場合の全件対照</summary>
    private WorkerResponse? NativeBaseline(WorkerRequest.Baseline request)
    {
        if (unfilteredRoster is null)
            return null;
        if (stuck is not null)
            return new WorkerResponse.Failed(stuck);
        if (!request.AttributeCoverage)
            return FullBaseline(request.TestIds, null);
        return accessor.ObserveHits is { } observe && unfilteredRoster.BindOwner() is { } owner
            ? ContextBaseline(request.TestIds, null, observe, owner)
            : null;
    }

    /// <summary>全件の最終結果を一度ずつ求める一括対照</summary>
    /// <param name="ids">観測した結果と照合する対照の名簿</param>
    /// <param name="selection">明示選択の必要なテスト。選択のない走査では不在</param>
    /// <returns>対照の順序に戻したテスト結果と実行全体の被覆</returns>
    private WorkerResponse.Baselined FullBaseline(
        IReadOnlyList<string> ids,
        IReadOnlyList<DiscoveredTest>? selection
    )
    {
        accessor.StartCoverage();
        var started = Stopwatch.GetTimestamp();
        var run = unfilteredRoster is not null
            ? FullSession(ids, false)
            : Session(selection, stopAtFirstFailure: false);
        var results = PlatformRoster.Results(ids, run);
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var tests = new WorkerTestResult[ids.Count];
        for (var i = 0; i < tests.Length; i++)
        {
            var result = results[ids[i]];
            var passed = result.State == "passed";
            tests[i] = new WorkerTestResult(
                result.Uid,
                result.DisplayName,
                result.DurationMs ?? 0,
                passed ? WorkerContract.StatusPassed : WorkerContract.StatusFailed,
                [],
                0,
                [],
                passed ? null : result.Failure ?? result.State
            );
        }
        var ambient = accessor.DrainHits().Union(accessor.DrainStaticHits()).ToArray();
        accessor.Activate(-1, long.MaxValue);
        return new WorkerResponse.Baselined(tests, ambient, elapsed);
    }
}
