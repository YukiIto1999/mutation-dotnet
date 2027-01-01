using System.Diagnostics;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>baseline 実行で要求したテストごとの結果と被覆を集める台帳</summary>
/// <remarks>
/// 要求した全テストに結果を一件ずつ返し観測できなかったテストは notrun として残す処理
/// 要求外のテストの結果やテスト結果の外の異常は被覆と結果の帰属を確かめられないため baseline 全体の失敗
/// </remarks>
public sealed class BaselineLedger
{
    /// <summary>変異 assembly の切替クラスへの操作</summary>
    private readonly SwitchAccessor accessor;

    /// <summary>要求したテストの一意識別子の要求順の控え</summary>
    private readonly IReadOnlyList<string> requested;

    /// <summary>テストの一意識別子から観測の累積への対応</summary>
    private readonly Dictionary<string, Entry> entries;

    /// <summary>テストに帰属させない観測で得た変異の連番</summary>
    private readonly HashSet<int> ambient = [];

    /// <summary>テスト結果の外で観測した異常の理由</summary>
    private readonly List<string> faults = [];

    /// <summary>対照の一括実行を測る起点(テストへの帰属を採る場合は不在)</summary>
    private readonly long? batchStarted;

    /// <summary>要求したテスト列に対する台帳の構築</summary>
    /// <param name="accessor">変異 assembly の切替クラスへの操作</param>
    /// <param name="requested">要求したテストの一意識別子の列(重複のない検査済みの列)</param>
    /// <param name="displayName">一意識別子からテストの表示名への対応</param>
    /// <param name="attributeCoverage">開始と結果の境界を使ってテストへの被覆の帰属を採る指定</param>
    public BaselineLedger(
        SwitchAccessor accessor,
        IReadOnlyList<string> requested,
        Func<string, string> displayName,
        bool attributeCoverage
    )
    {
        this.accessor = accessor;
        this.requested = requested;
        entries = requested.ToDictionary(
            id => id,
            id => new Entry(displayName(id)),
            StringComparer.Ordinal
        );
        batchStarted = attributeCoverage ? null : Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// テスト一件の開始の記録
    /// それまでの観測の帰属先はテスト境界の外
    /// </summary>
    /// <param name="testId">開始したテストの一意識別子</param>
    public void Start(string testId)
    {
        if (Lookup(testId) is null || batchStarted is not null)
        {
            return;
        }

        DrainAmbient();
        accessor.TakeHitCount();
    }

    /// <summary>テスト一件の結果の記録と開始以降の観測の帰属</summary>
    /// <param name="testId">結果を観測したテストの一意識別子</param>
    /// <param name="ms">実行の所要時間</param>
    /// <param name="state">観測した結果(結果を得られなかったときは不在)</param>
    /// <param name="failure">失敗したときの記述(失敗でなければ不在)</param>
    public void Settle(string testId, double ms, TestResultKind? state, string? failure = null)
    {
        if (Lookup(testId) is not { } entry)
        {
            return;
        }

        entry.Ms += ms;
        if (batchStarted is null)
        {
            AttributeCoverage(entry);
        }

        RecordOutcome(entry, state);
        if (state == TestResultKind.Failed)
        {
            entry.Failure ??= failure;
        }
    }

    /// <summary>テスト境界内の観測の帰属</summary>
    /// <param name="entry">観測したテストの集計先</param>
    private void AttributeCoverage(Entry entry)
    {
        if (accessor.DrainHits() is { Length: > 0 } hits)
        {
            (entry.Hits ??= []).UnionWith(hits);
        }

        if (accessor.DrainStaticHits() is { Length: > 0 } staticHits)
        {
            (entry.StaticHits ??= []).UnionWith(staticHits);
            ambient.UnionWith(staticHits);
        }

        entry.ProbeCount += accessor.TakeHitCount();
    }

    /// <summary>既に得た結果を消さない完了状態の記録</summary>
    /// <param name="entry">観測したテストの集計先</param>
    /// <param name="state">終了時の状態(不在なら結果を得られなかった観測)</param>
    private static void RecordOutcome(Entry entry, TestResultKind? state)
    {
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
            default:
                entry.Incomplete = true;
                break;
        }
    }

    /// <summary>テスト結果の外で観測した異常の記録</summary>
    /// <param name="reason">異常の内容</param>
    public void Fault(string reason) => faults.Add(reason);

    /// <summary>個々のテストへ帰属させなかった残りの被覆の取り込み</summary>
    public void Finish() => DrainAmbient();

    /// <summary>台帳からの baseline の応答の組み立て</summary>
    /// <returns>要求順の全テストの結果(異常を観測したときは理由付きの失敗)</returns>
    public WorkerResponse Response()
    {
        if (faults.Count > 0)
        {
            return new WorkerResponse.Failed(
                $"baseline でテスト結果の外の異常を観測したため、結果と被覆の帰属を確かめられない: {string.Join(" / ", faults)}"
            );
        }

        var batchMs = batchStarted is { } started
            ? Stopwatch.GetElapsedTime(started).TotalMilliseconds
            : (double?)null;
        var results = requested
            .Select(id =>
            {
                var entry = entries[id];
                var status = entry.Status();
                return new WorkerTestResult(
                    id,
                    entry.Name,
                    entry.Ms,
                    status,
                    entry.Hits?.ToArray() ?? [],
                    entry.ProbeCount,
                    entry.StaticHits?.ToArray() ?? [],
                    status == WorkerContract.StatusFailed ? entry.Failure : null
                );
            })
            .ToArray();
        return new WorkerResponse.Baselined(results, ambient.ToArray(), batchMs);
    }

    /// <summary>要求したテストの累積(要求外なら異常として記録して不在)</summary>
    private Entry? Lookup(string testId)
    {
        if (entries.TryGetValue(testId, out var entry))
        {
            return entry;
        }

        faults.Add($"要求していないテスト {testId} の結果が届いた");
        return null;
    }

    /// <summary>まだ帰属させていない被覆の取り込み</summary>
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

        /// <summary>結果を得られなかった終了の観測</summary>
        public bool Incomplete { get; set; }

        /// <summary>最初に観測した失敗の記述</summary>
        public string? Failure { get; set; }

        public long ProbeCount { get; set; }

        /// <summary>このテストの境界内で通った変異の連番</summary>
        public HashSet<int>? Hits { get; set; }

        /// <summary>このテストに帰属する静的初期化で通った変異の連番</summary>
        public HashSet<int>? StaticHits { get; set; }

        /// <summary>失敗や欠落を後続の成功で隠さない集計結果</summary>
        public string Status() =>
            (Failed, Skipped, Incomplete, Passed) switch
            {
                (> 0, _, _, _) => WorkerContract.StatusFailed,
                (_, > 0, _, _) => WorkerContract.StatusSkipped,
                (_, _, true, _) => WorkerContract.StatusNotRun,
                (_, _, _, > 0) => WorkerContract.StatusPassed,
                _ => WorkerContract.StatusNotRun,
            };
    }
}

/// <summary>テスト基盤が報告した一テストの結果の種別</summary>
public enum TestResultKind
{
    /// <summary>成功</summary>
    Passed,

    /// <summary>assertion の失敗・例外・テスト単位の時間切れによる失敗</summary>
    Failed,

    /// <summary>skip か inconclusive など成功とも失敗とも言えない結果</summary>
    Skipped,
}
