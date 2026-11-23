using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>baseline 実行で要求したテストごとの結果と被覆を集める台帳</summary>
/// <remarks>
/// 要求した全テストに結果を一件ずつ返し、観測できなかったテストは notrun として残す
/// 要求外のテストの結果やテスト結果の外の異常は、被覆と結果の帰属を確かめられないため baseline 全体の失敗にする
/// </remarks>
public sealed class BaselineLedger
{
    /// <summary>変異 assembly の切替クラスへの操作</summary>
    private readonly SwitchAccessor accessor;

    /// <summary>要求したテストの一意識別子の要求順の控え</summary>
    private readonly IReadOnlyList<string> requested;

    /// <summary>テストの一意識別子から観測の累積への対応</summary>
    private readonly Dictionary<string, Entry> entries;

    /// <summary>テスト境界の外で観測した変異の連番</summary>
    private readonly HashSet<int> ambient = [];

    /// <summary>テスト結果の外で観測した異常の理由</summary>
    private readonly List<string> faults = [];

    /// <summary>要求したテスト列に対する台帳の構築</summary>
    /// <param name="accessor">変異 assembly の切替クラスへの操作</param>
    /// <param name="requested">要求したテストの一意識別子の列。重複のない検査済みの列</param>
    /// <param name="displayName">一意識別子からテストの表示名への対応</param>
    public BaselineLedger(SwitchAccessor accessor, IReadOnlyList<string> requested, Func<string, string> displayName)
    {
        this.accessor = accessor;
        this.requested = requested;
        entries = requested.ToDictionary(id => id, id => new Entry(displayName(id)), StringComparer.Ordinal);
    }

    /// <summary>テスト一件の開始の記録。それまでの観測はテスト境界の外に帰属させる</summary>
    /// <param name="testId">開始したテストの一意識別子</param>
    public void Start(string testId)
    {
        if (Lookup(testId) is null)
        {
            return;
        }

        DrainAmbient();
        accessor.TakeHitCount();
    }

    /// <summary>テスト一件の結果の記録と、開始以降の観測の帰属</summary>
    /// <param name="testId">結果を観測したテストの一意識別子</param>
    /// <param name="ms">実行の所要時間</param>
    /// <param name="state">観測した結果。結果を得られなかったときは不在</param>
    public void Settle(string testId, double ms, TestResultKind? state)
    {
        if (Lookup(testId) is not { } entry)
        {
            return;
        }

        entry.Ms += ms;
        entry.Hits.UnionWith(accessor.DrainHits());
        var staticHits = accessor.DrainStaticHits();
        entry.StaticHits.UnionWith(staticHits);
        ambient.UnionWith(staticHits);
        entry.ProbeCount += accessor.TakeHitCount();
        switch (state)
        {
            case TestResultKind.Passed:
                entry.Passed++;
                break;
            case TestResultKind.Failed:
                entry.Failed++;
                break;
            case TestResultKind.Skipped:
                entry.Skipped++;
                break;
        }
    }

    /// <summary>テスト結果の外で観測した異常の記録</summary>
    /// <param name="reason">異常の内容</param>
    public void Fault(string reason) => faults.Add(reason);

    /// <summary>実行の終わりに残った観測のテスト境界の外への帰属</summary>
    public void Finish() => DrainAmbient();

    /// <summary>台帳からの baseline の応答の組み立て</summary>
    /// <returns>要求順の全テストの結果。異常を観測したときは理由付きの失敗</returns>
    public WorkerResponse Response()
    {
        if (faults.Count > 0)
        {
            return new WorkerResponse.Failed(
                $"baseline でテスト結果の外の異常を観測したため、結果と被覆の帰属を確かめられない: {string.Join(" / ", faults)}"
            );
        }

        var results = requested
            .Select(id =>
            {
                var entry = entries[id];
                var status = entry.Status();
                return new WorkerTestResult(
                    id,
                    entry.Name,
                    entry.Ms,
                    status == WorkerContract.StatusPassed,
                    entry.Hits.ToArray(),
                    entry.ProbeCount,
                    entry.StaticHits.ToArray(),
                    status
                );
            })
            .ToArray();
        return new WorkerResponse.Baselined(results, ambient.ToArray());
    }

    /// <summary>要求したテストの累積。要求外なら異常として記録して不在</summary>
    private Entry? Lookup(string testId)
    {
        if (entries.TryGetValue(testId, out var entry))
        {
            return entry;
        }

        faults.Add($"要求していないテスト {testId} の結果が届いた");
        return null;
    }

    /// <summary>テスト境界の外の観測の取り込み</summary>
    private void DrainAmbient()
    {
        ambient.UnionWith(accessor.DrainHits());
        ambient.UnionWith(accessor.DrainStaticHits());
    }

    /// <summary>一テストの観測の累積</summary>
    /// <param name="name">テストの表示名</param>
    private sealed class Entry(string name)
    {
        public string Name { get; } = name;

        public double Ms { get; set; }

        public int Passed { get; set; }

        public int Failed { get; set; }

        public int Skipped { get; set; }

        public long ProbeCount { get; set; }

        public HashSet<int> Hits { get; } = [];

        public HashSet<int> StaticHits { get; } = [];

        /// <summary>累積した結果の種別。一件でも失敗なら失敗、失敗がなく skip があれば skip、成功だけなら成功、結果がなければ未実行</summary>
        public string Status() =>
            (Failed, Skipped, Passed) switch
            {
                ( > 0, _, _) => WorkerContract.StatusFailed,
                (_, > 0, _) => WorkerContract.StatusSkipped,
                (_, _, > 0) => WorkerContract.StatusPassed,
                _ => WorkerContract.StatusNotRun,
            };
    }
}

/// <summary>テスト基盤が報告した一テストの結果の種別</summary>
public enum TestResultKind
{
    /// <summary>成功</summary>
    Passed,

    /// <summary>assertion の失敗、例外、テスト単位の時間切れによる失敗</summary>
    Failed,

    /// <summary>skip か、inconclusive など成功とも失敗とも言えない結果</summary>
    Skipped,
}
