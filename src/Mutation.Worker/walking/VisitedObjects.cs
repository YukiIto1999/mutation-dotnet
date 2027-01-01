using System.Runtime.CompilerServices;

namespace Mutation.Worker;

/// <summary>一回の採取で辿った object と持ち主の側ごとの番号</summary>
internal sealed class VisitedObjects
{
    /// <summary>open addressing の表(大きさは二の冪)</summary>
    private Entry[] entries = new Entry[1024];

    /// <summary>辿った object の数</summary>
    internal int Count { get; private set; }

    /// <summary>object の記録(返した参照は次に呼ぶまで有効)</summary>
    /// <param name="item">辿った object</param>
    /// <returns>
    /// 両方の側の番号の置き場所
    /// 初めて辿った object では両方とも 0
    /// </returns>
    internal ref Entry Visit(object item)
    {
        if (Count * 2 >= entries.Length)
        {
            Grow();
        }

        ref var entry = ref Find(entries, item);
        if (entry.Item is null)
        {
            entry.Item = item;
            Count++;
        }

        return ref entry;
    }

    /// <summary>照合と照合の間にテストの object の寿命を延ばさないための記録の消去</summary>
    internal void Clear()
    {
        Array.Clear(entries);
        Count = 0;
    }

    /// <summary>object の記録か記録を置ける最初の空き</summary>
    private static ref Entry Find(Entry[] table, object item)
    {
        var mask = table.Length - 1;
        var slot = RuntimeHelpers.GetHashCode(item) & mask;
        while (table[slot].Item is { } held && !ReferenceEquals(held, item))
        {
            slot = (slot + 1) & mask;
        }

        return ref table[slot];
    }

    /// <summary>表の拡大</summary>
    private void Grow()
    {
        var larger = new Entry[entries.Length * 2];
        foreach (var entry in entries)
        {
            if (entry.Item is { } item)
            {
                Find(larger, item) = entry;
            }
        }

        entries = larger;
    }

    /// <summary>表の一件</summary>
    internal struct Entry
    {
        /// <summary>辿った object</summary>
        internal object? Item;

        /// <summary>対象とテストの側での番号(まだ番号が無ければ 0)</summary>
        internal ulong Program;

        /// <summary>library の側での番号(まだ番号が無ければ 0)</summary>
        internal ulong Library;
    }
}
