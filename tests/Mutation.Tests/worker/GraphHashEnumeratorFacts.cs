extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;
using static Mutation.Tests.GraphHashFacts;

namespace Mutation.Tests;

/// <summary>列挙子を作った後に collection を変更して同じ中身へ戻しても列挙子の hash が変更を区別する検査</summary>
public sealed class GraphHashEnumeratorFacts
{
    /// <summary>作った後に collection が変わった列挙子は collection を同じ中身に戻しても別の hash になり collection だけなら同じ hash に戻ること</summary>
    [Test]
    public async Task Enumerators_invalidated_by_a_restored_change_hash_differently()
    {
        var cursors = Cursors();
        var hash = new GraphHash(_ => null);

        var missed = new List<string>();
        foreach (var (kind, collection, enumerator, refill) in cursors)
        {
            var (kept, valid) = (Of(hash, collection), Of(hash, enumerator));
            refill();
            if (Of(hash, collection) != kept || Of(hash, enumerator) == valid)
            {
                missed.Add(kind);
            }
        }

        await Assert.That(missed).IsEmpty();
    }

    /// <summary>collection の種類ごとにまとめた collection・列挙子・同じ中身に入れ直す操作</summary>
    /// <returns>種類の名前と collection と列挙子と操作の組の列</returns>
    private static (string Kind, object Collection, object Enumerator, Action Refill)[] Cursors()
    {
        (string Kind, object Collection, object Enumerator, Action Refill)[] cursors =
        [
            .. ListCursors(),
            .. NonListCursors(),
        ];
        return cursors;
    }

    /// <summary>List の列挙子をそのままにした場合と struct の field に置いた場合の組</summary>
    /// <returns>種類の名前と collection と列挙子と操作の組の列</returns>
    private static (
        string Kind,
        object Collection,
        object Enumerator,
        Action Refill
    )[] ListCursors() =>
        [
            Cursor(
                "list",
                new List<int>(),
                list => list.GetEnumerator(),
                list =>
                {
                    list.Clear();
                    list.Add(1);
                }
            ),
            Cursor(
                "struct field",
                new List<int>(),
                list => new EnumeratorSlot { Walking = list.GetEnumerator(), Idle = default },
                list =>
                {
                    list.Clear();
                    list.Add(1);
                }
            ),
        ];

    /// <summary>List 以外の collection の列挙子の組</summary>
    /// <returns>種類の名前と collection と列挙子と操作の組の列</returns>
    private static (
        string Kind,
        object Collection,
        object Enumerator,
        Action Refill
    )[] NonListCursors() =>
        [
            Cursor(
                "hash set",
                new HashSet<int>(),
                set => set.GetEnumerator(),
                set =>
                {
                    set.Clear();
                    set.Add(1);
                }
            ),
            Cursor(
                "queue",
                new Queue<int>(),
                queue => queue.GetEnumerator(),
                queue =>
                {
                    queue.Clear();
                    queue.Enqueue(1);
                }
            ),
            Cursor(
                "stack",
                new Stack<int>(),
                stack => stack.GetEnumerator(),
                stack =>
                {
                    stack.Clear();
                    stack.Push(1);
                }
            ),
            Cursor(
                "dictionary keys",
                new Dictionary<int, int>(),
                map => map.Keys.GetEnumerator(),
                map =>
                {
                    map.Clear();
                    map.Add(1, 1);
                }
            ),
        ];

    /// <summary>中身を一度入れた collection・その列挙子・同じ中身に入れ直す操作</summary>
    private static (string Kind, object Collection, object Enumerator, Action Refill) Cursor<T>(
        string kind,
        T collection,
        Func<T, object> enumerate,
        Action<T> refill
    )
        where T : notnull
    {
        refill(collection);
        return (kind, collection, enumerate(collection), () => refill(collection));
    }

    /// <summary>列挙子を struct のまま抱える object</summary>
    private sealed class EnumeratorSlot
    {
        /// <summary>作った列挙子</summary>
        internal List<int>.Enumerator Walking;

        /// <summary>何も列挙しない既定値の列挙子</summary>
        internal List<int>.Enumerator Idle;
    }
}
