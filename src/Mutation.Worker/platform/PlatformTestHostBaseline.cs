using System.Diagnostics;
using Mutation.Protocol;

namespace Mutation.Worker;

public sealed partial class PlatformTestHost
{
    /// <inheritdoc />
    public WorkerResponse Baseline(WorkerRequest.Baseline request)
    {
        var testIds = request.TestIds;
        if (request is { RequireFullRoster: true, AttributeCoverage: false } && SupportsUnfilteredRoster)
        {
            return stuck is null ? FullBaseline(testIds, null) : new WorkerResponse.Failed(stuck);
        }

        var byId = Index().ById;
        if (request.RequireFullRoster && byId.Count != testIds.Count)
        {
            return new WorkerResponse.Failed("inactive test roster differs from the original baseline");
        }
        if (Refusal(testIds, byId) is { } refusal)
        {
            return refusal;
        }
        if (!request.AttributeCoverage && request.RequireFullRoster)
        {
            return FullBaseline(testIds, testIds.Select(id => byId[id]).ToArray());
        }

        accessor.StartCoverage();
        var ledger = new BaselineLedger(accessor, testIds, id => byId[id].DisplayName, request.AttributeCoverage);
        if (request.AttributeCoverage)
        {
            AttributeBaseline(testIds, byId, ledger);
        }
        else
        {
            BatchBaseline(testIds, byId, ledger);
        }

        ledger.Finish();
        accessor.Activate(-1, long.MaxValue);
        return ledger.Response();
    }

    /// <summary>全件の最終結果を一度ずつ求める一括対照</summary>
    /// <param name="ids">観測した結果と照合する対照の名簿</param>
    /// <param name="selection">明示選択の必要なテスト。選択のない走査では不在</param>
    /// <returns>対照の順序に戻したテスト結果と実行全体の被覆</returns>
    private WorkerResponse.Baselined FullBaseline(IReadOnlyList<string> ids, IReadOnlyList<DiscoveredTest>? selection)
    {
        accessor.StartCoverage();
        var started = Stopwatch.GetTimestamp();
        var run = nativeRoster is not null ? FullSession(ids, false) : Session(selection, stopAtFirstFailure: false);
        var results = PlatformRoster.Results(ids, run);
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var tests = new WorkerTestResult[ids.Count];
        for (var i = 0; i < tests.Length; i++)
        {
            var result = results[ids[i]];
            var passed = result.State == "passed";
            tests[i] = new WorkerTestResult(result.Uid, result.DisplayName, 0, passed, [], 0, [],
                passed ? WorkerContract.StatusPassed : WorkerContract.StatusFailed);
        }
        var ambient = accessor.DrainHits().Union(accessor.DrainStaticHits()).ToArray();
        accessor.Activate(-1, long.MaxValue);
        return new WorkerResponse.Baselined(tests, ambient, elapsed);
    }

    /// <summary>review でテスト単位の帰属を採る個別 session の実行</summary>
    /// <param name="testIds">要求順の識別子</param>
    /// <param name="byId">発見したテストの索引</param>
    /// <param name="ledger">被覆と結果の記録先</param>
    private void AttributeBaseline(
        IReadOnlyList<string> testIds, Dictionary<string, DiscoveredTest> byId, BaselineLedger ledger)
    {
        foreach (var id in testIds)
        {
            ledger.Start(id);
            var stopwatch = Stopwatch.StartNew();
            var run = Session([byId[id]], stopAtFirstFailure: false);
            var elapsed = stopwatch.Elapsed.TotalMilliseconds;
            var results = run.Events.Where(e => e.State != "in-progress").ToArray();
            foreach (var other in run.Events.Where(e => e.Uid != id).Select(e => e.Uid).Distinct(StringComparer.Ordinal))
            {
                ledger.Fault($"要求していないテスト {other} の結果が届いた");
            }

            foreach (var fault in run.Faults)
            {
                ledger.Fault(fault);
            }

            var own = results.Where(e => e.Uid == id).ToArray();
            if (own.Length == 0)
            {
                ledger.Settle(id, elapsed, null);
            }

            foreach (var result in own)
            {
                ledger.Settle(id, elapsed, State(result.State));
                elapsed = 0;
            }

            if (stuck is not null)
            {
                break;
            }
        }
    }

    /// <summary>共有 fixture の寿命を保った一つの session での対照の実行</summary>
    /// <param name="ids">要求順の識別子</param>
    /// <param name="byId">発見したテストの索引</param>
    /// <param name="ledger">実行全体の被覆とテスト結果の記録先</param>
    private void BatchBaseline(IReadOnlyList<string> ids, Dictionary<string, DiscoveredTest> byId, BaselineLedger ledger)
    {
        var run = Session(ids.Select(id => byId[id]).ToArray(), stopAtFirstFailure: false);
        foreach (var fault in run.Faults)
        {
            ledger.Fault(fault);
        }

        foreach (var result in run.Events)
        {
            if (result.State == "in-progress")
            {
                ledger.Start(result.Uid);
            }
            else
            {
                ledger.Settle(result.Uid, 0, State(result.State));
            }
        }
    }

}
