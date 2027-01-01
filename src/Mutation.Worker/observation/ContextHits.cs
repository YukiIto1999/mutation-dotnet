using Mutation.Platform;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>同じテスト文脈を引き継いだ複数の task が通過した変異</summary>
/// <remarks>
/// probe ごとに呼ばれるので記録は lock も割り当ても持たず変異の連番を添字にした bit の表への比較交換だけ
/// 最初の記録で一度だけ作る表
/// </remarks>
/// <param name="mutantCount">切替クラスが持つ変異の総数(記録する連番はこの総数より小さい値)</param>
internal sealed class ContextHits(int mutantCount)
{
    private int[]? hits;
    private int[]? statics;
    private long probes;

    /// <summary>一回の probe の記録</summary>
    /// <param name="site">通過した変異の連番</param>
    /// <param name="inStatic">static 初期化の文脈での通過か</param>
    public void Record(int site, bool inStatic)
    {
        Interlocked.Increment(ref probes);
        var table = inStatic
            ? Volatile.Read(ref statics) ?? Create(ref statics)
            : Volatile.Read(ref hits) ?? Create(ref hits);
        ref var word = ref table[site >> 5];
        var mask = 1 << (site & 31);
        var value = Volatile.Read(ref word);
        while ((value & mask) == 0)
        {
            var seen = Interlocked.CompareExchange(ref word, value | mask, value);
            if (seen == value)
                return;
            value = seen;
        }
    }

    /// <summary>テストの完了通知と記録した被覆からのテスト結果</summary>
    public WorkerTestResult Result(PlatformEvent update, string status, double fallbackMs) =>
        new(
            update.Uid,
            update.DisplayName,
            update.DurationMs ?? fallbackMs,
            status,
            Sites(Volatile.Read(ref hits)),
            Interlocked.Read(ref probes),
            Sites(Volatile.Read(ref statics)),
            status == WorkerContract.StatusFailed ? update.Failure : null
        );

    /// <summary>通過した変異の全て (static 初期化の文脈を含む) の集合への追加</summary>
    public void CopyTo(HashSet<int> ambient)
    {
        ambient.UnionWith(Sites(Volatile.Read(ref hits)));
        ambient.UnionWith(Sites(Volatile.Read(ref statics)));
    }

    /// <summary>今までの記録の写し</summary>
    public (int[] Hits, int[] Statics, long Probes) Snapshot() =>
        (
            Sites(Volatile.Read(ref hits)),
            Sites(Volatile.Read(ref statics)),
            Interlocked.Read(ref probes)
        );

    /// <summary>
    /// 最初の記録での表の作成
    /// 競合した側が使うのは先に置かれた表
    /// </summary>
    private int[] Create(ref int[]? slot) =>
        Interlocked.CompareExchange(ref slot, new int[(mutantCount + 31) / 32], null) ?? slot;

    /// <summary>bit の立った連番の昇順の列</summary>
    private static int[] Sites(int[]? table)
    {
        if (table is null)
            return [];
        var sites = new List<int>();
        for (var i = 0; i < table.Length; i++)
        {
            for (
                var word = unchecked((uint)Volatile.Read(ref table[i]));
                word != 0;
                word &= word - 1
            )
            {
                sites.Add((i << 5) + System.Numerics.BitOperations.TrailingZeroCount(word));
            }
        }

        return [.. sites];
    }
}

/// <summary>probe を今のテスト文脈の記録へ振り分ける観測者</summary>
/// <remarks>テストの一意識別子は同じテストの間は同じ文字列の実体なので thread ごとに直前の識別子と記録先を覚え参照が一致すれば文字列の hash を引かない処理</remarks>
/// <param name="entries">要求したテストの一意識別子ごとの記録先</param>
/// <param name="ambient">テストの文脈の外か要求していないテストでの通過の記録先</param>
/// <param name="owner">今の非同期文脈で走っているテストの一意識別子(テストの外では不在)</param>
internal sealed class ContextAttribution(
    IReadOnlyDictionary<string, ContextHits> entries,
    ContextHits ambient,
    Func<string?> owner
)
{
    private readonly IReadOnlyDictionary<string, ContextHits> entries = entries;
    private readonly ContextHits ambient = ambient;

    [ThreadStatic]
    private static ContextAttribution? cachedBy;

    [ThreadStatic]
    private static string? cachedUid;

    [ThreadStatic]
    private static ContextHits? cachedEntry;

    /// <summary>一回の probe を今のテスト文脈の記録へ振り分ける処理</summary>
    /// <param name="site">通過した変異の連番</param>
    /// <param name="inStatic">static 初期化の文脈での通過か</param>
    public void Record(int site, bool inStatic)
    {
        if (owner() is not { } uid)
        {
            ambient.Record(site, inStatic);
            return;
        }

        Entry(this, uid).Record(site, inStatic);
    }

    /// <summary>この thread が直前に引いた記録先か識別子から引き直した記録先</summary>
    /// <param name="by">振り分けを行う観測者</param>
    /// <param name="uid">今の非同期文脈で走っているテストの一意識別子</param>
    private static ContextHits Entry(ContextAttribution by, string uid)
    {
        if (
            !ReferenceEquals(cachedBy, by)
            || !ReferenceEquals(cachedUid, uid)
            || cachedEntry is null
        )
        {
            cachedEntry = by.entries.TryGetValue(uid, out var known) ? known : by.ambient;
            cachedUid = uid;
            cachedBy = by;
        }

        return cachedEntry;
    }
}
