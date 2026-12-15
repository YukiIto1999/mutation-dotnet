using System.Diagnostics;
using Mutation.Protocol;
using ContextHits = Mutation.Worker.TUnitRoster.ContextHits;

namespace Mutation.Worker;

public sealed partial class PlatformTestHost
{
    /// <inheritdoc />
    public WorkerResponse Baseline(WorkerRequest.Baseline request)
    {
        var testIds = request.TestIds;
        if (request.RequireFullRoster && NativeBaseline(request) is { } full) return full;

        var byId = Index().ById;
        if (request.RequireFullRoster && byId.Count != testIds.Count)
        {
            return new WorkerResponse.Failed("inactive test roster differs from the original baseline");
        }
        if (Refusal(testIds, byId) is { } refusal)
        {
            return refusal;
        }

        if (request.RecordOrder)
        {
            return request.AttributeCoverage
                ? units.Baseline(WalkUnits(testIds, byId), id => byId[id].DisplayName, Shared(testIds, byId))
                : new WorkerResponse.Failed("the execution order is recorded only by a serial control that attributes coverage");
        }
        if (!request.AttributeCoverage && request.RequireFullRoster)
        {
            return FullBaseline(testIds, testIds.Select(id => byId[id]).ToArray());
        }

        if (request.AttributeCoverage && testIds.Count > 1 && accessor.ObserveHits is { } observe
            && nativeRoster?.BindOwner() is { } owner)
        {
            return ContextBaseline(testIds, byId, observe, owner);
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

    /// <summary>選別前の名簿を同じ実行内で照合できる場合の全件対照</summary>
    private WorkerResponse? NativeBaseline(WorkerRequest.Baseline request)
    {
        if (nativeRoster is null) return null;
        if (stuck is not null) return new WorkerResponse.Failed(stuck);
        if (!request.AttributeCoverage) return FullBaseline(request.TestIds, null);
        return accessor.ObserveHits is { } observe && nativeRoster.BindOwner() is { } owner
            ? ContextBaseline(request.TestIds, null, observe, owner) : null;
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

    /// <summary>同じ session で実行した各テストの UID による被覆の帰属</summary>
    private WorkerResponse ContextBaseline(IReadOnlyList<string> ids, Dictionary<string, DiscoveredTest>? byId,
        Action<Action<int, bool>?> observe, Func<string?> owner)
    {
        var entries = ids.ToDictionary(id => id, _ => new ContextHits(), StringComparer.Ordinal);
        var ambient = new ContextHits();
        var watch = Stopwatch.StartNew();
        accessor.StartCoverage();
        PlatformRun run;
        observe((site, inStatic) =>
        {
            var entry = owner() is { } uid && entries.TryGetValue(uid, out var known) ? known : ambient;
            entry.Record(site, inStatic);
        });
        try
        {
            run = byId is null ? FullSession(ids, false) : Session(ids.Select(id => byId[id]).ToArray(), stopAtFirstFailure: false);
        }
        finally
        {
            observe(null);
            accessor.Activate(-1, long.MaxValue);
        }
        if (run.Stuck || run.Faults.Count != 0 || run.ExitCode is not (null or 0))
        {
            return new WorkerResponse.Failed($"incomplete attributed session: exit {run.ExitCode}: {string.Join(" / ", run.Faults)}");
        }
        return ContextResults(ids, entries, ambient, run, watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>要求した UID の完了通知と走行中に記録した被覆の対応</summary>
    private WorkerResponse ContextResults(IReadOnlyList<string> ids, Dictionary<string, ContextHits> entries,
        ContextHits ambient, PlatformRun run, double batchMs)
    {
        var results = new Dictionary<string, WorkerTestResult>(ids.Count, StringComparer.Ordinal);
        var outside = accessor.DrainHits().Concat(accessor.DrainStaticHits()).ToHashSet();
        foreach (var update in run.Events)
        {
            if (!entries.TryGetValue(update.Uid, out var entry))
                return new WorkerResponse.Failed($"unexpected test UID '{update.Uid}' in attributed session");
            if (update.State is "in-progress" or "discovered" or "") continue;
            var status = State(update.State) switch
            {
                TestResultKind.Passed => WorkerContract.StatusPassed,
                TestResultKind.Failed => WorkerContract.StatusFailed,
                TestResultKind.Skipped => WorkerContract.StatusSkipped,
                _ => WorkerContract.StatusNotRun,
            };
            var row = entry.Result(update, status, batchMs);
            outside.UnionWith(row.StaticHits!);
            if (!results.TryAdd(update.Uid, row))
                return new WorkerResponse.Failed($"duplicate terminal result for '{update.Uid}' in attributed session");
        }
        if (results.Count != ids.Count) return new WorkerResponse.Failed("missing terminal result in attributed session");
        ambient.CopyTo(outside);
        return new WorkerResponse.Baselined(ids.Select(id => results[id]).ToArray(), outside.ToArray());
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
