using System.Runtime.CompilerServices;

namespace Mutation.Worker;

/// <summary>一回の graph の走査で辿った object と、持ち主の側ごとの辿った順の番号</summary>
/// <remarks>
/// 一回の照合は数千の根を一つずつ辿り、大半は数個の object しか持たない。根ごとに表の全体を消すと費用が最大の graph の大きさで決まるので、世代の番号だけを進めて前の走査の記録を無効にする
/// </remarks>
internal sealed class VisitedObjects
{
    /// <summary>open addressing の表。大きさは二の冪</summary>
    private Entry[] entries = new Entry[1024];

    /// <summary>今の走査の世代。表の初期値の 0 と重ならない</summary>
    private int generation = 1;

    /// <summary>今の走査で辿った object の数</summary>
    internal int Count { get; private set; }

    /// <summary>対象とテストの側から辿った object の数</summary>
    private int fromProgram;

    /// <summary>library の側から辿った object の数</summary>
    private int fromLibrary;

    /// <summary>object の登録</summary>
    /// <param name="item">辿った object</param>
    /// <param name="from">参照を持っていた側</param>
    /// <param name="order">この走査でその側から初めて辿った順の、1 から始まる番号</param>
    /// <returns>この走査でどちらの側からも初めて辿ったなら真</returns>
    internal bool Add(object item, StateOwner from, out int order)
    {
        if (Count * 2 >= entries.Length)
        {
            Grow();
        }

        ref var entry = ref Find(entries, item);
        var first = entry.Generation != generation;
        if (first)
        {
            entry = new Entry { Item = item, Generation = generation };
            Count++;
        }

        ref var number = ref entry.FromProgram;
        ref var last = ref fromProgram;
        if (from == StateOwner.Library)
        {
            number = ref entry.FromLibrary;
            last = ref fromLibrary;
        }

        if (number == 0)
        {
            number = ++last;
        }

        order = number;
        return first;
    }

    /// <summary>次の走査の始まり。前の走査の記録を無効にする</summary>
    internal void Restart()
    {
        generation++;
        Forget();
    }

    /// <summary>表が持つ object への参照の解放。照合と照合の間に、テストの object の寿命を延ばさない</summary>
    internal void Release()
    {
        Array.Clear(entries);
        generation = 1;
        Forget();
    }

    /// <summary>数と番号の始めからのやり直し</summary>
    private void Forget()
    {
        Count = 0;
        fromProgram = 0;
        fromLibrary = 0;
    }

    /// <summary>object の記録か、記録を置ける最初の空き</summary>
    private ref Entry Find(Entry[] table, object item)
    {
        var mask = table.Length - 1;
        var slot = RuntimeHelpers.GetHashCode(item) & mask;
        while (table[slot].Generation == generation && !ReferenceEquals(table[slot].Item, item))
        {
            slot = (slot + 1) & mask;
        }

        return ref table[slot];
    }

    /// <summary>表の拡大。今の走査の記録だけを移す</summary>
    private void Grow()
    {
        var larger = new Entry[entries.Length * 2];
        foreach (var entry in entries)
        {
            if (entry.Generation == generation)
            {
                Find(larger, entry.Item!) = entry;
            }
        }

        entries = larger;
    }

    /// <summary>表の一件</summary>
    private struct Entry
    {
        /// <summary>辿った object</summary>
        internal object? Item;

        /// <summary>記録した走査の世代</summary>
        internal int Generation;

        /// <summary>対象とテストの側から辿った順の番号。まだ辿っていなければ 0</summary>
        internal int FromProgram;

        /// <summary>library の側から辿った順の番号。まだ辿っていなければ 0</summary>
        internal int FromLibrary;
    }
}
