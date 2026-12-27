extern alias mutationWorker;

using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>状態の照合に使う、object graph の hash の検査</summary>
public sealed class GraphHashFacts
{
    /// <summary>値がどの形で置かれていても、書き換えれば hash が変わり、書き戻せば元の hash に戻ること</summary>
    [Test]
    public async Task Every_layout_is_read_and_restored_values_hash_the_same()
    {
        var holder = new Holder();
        var chain = Chain(2_000);
        (string Layout, object Root, Action Change, Action Restore)[] layouts =
        [
            ("double field", holder, () => holder.Ratio = 2.5, () => holder.Ratio = 0),
            ("decimal field", holder, () => holder.Price = 0.1m, () => holder.Price = 0),
            ("nullable field", holder, () => holder.Limit = 0, () => holder.Limit = null),
            ("boxed value", holder, () => holder.Item = 2, () => holder.Item = null),
            (
                "string in a struct",
                holder,
                () => holder.Pair.Text = "b",
                () => holder.Pair.Text = null
            ),
            (
                "inline array",
                holder,
                () => holder.Slots[2] = 7,
                () => holder.Slots = new InlineArray3<int>()
            ),
            ("private field of a base type", holder, () => holder.Seal += 3, () => holder.Seal = 0),
            (
                "enum array",
                holder.Days,
                () => holder.Days[1] = DayOfWeek.Friday,
                () => holder.Days[1] = DayOfWeek.Sunday
            ),
            (
                "struct array",
                holder.Pairs,
                () => holder.Pairs[1].Weight = 1.5f,
                () => holder.Pairs[1].Weight = 0
            ),
            (
                "two-dimensional array",
                holder.Grid,
                () => holder.Grid[1, 2] = "x",
                () => holder.Grid[1, 2] = null
            ),
            (
                "array dimensions",
                holder,
                () => holder.Table = new int[3, 2],
                () => holder.Table = new int[2, 3]
            ),
            (
                "list with spare capacity",
                holder.Names,
                () => holder.Names.Add("b"),
                () => holder.Names.RemoveRange(1, holder.Names.Count - 1)
            ),
            (
                "runtime method",
                holder,
                () => holder.Compute = holder.Methods[1],
                () => holder.Compute = holder.Methods[0]
            ),
            ("long chain", chain[0], () => chain[^1].Value = 1, () => chain[^1].Value = 0),
        ];
        var hash = new GraphHash(_ => null);

        var missed = new List<string>();
        foreach (var (layout, root, change, restore) in layouts)
        {
            restore();
            var before = Of(hash, root);
            change();
            var changed = Of(hash, root);
            restore();
            if (changed == before || Of(hash, root) != before)
            {
                missed.Add(layout);
            }
        }

        await Assert.That(missed).IsEmpty();
    }

    /// <summary>作った後に collection が変わった列挙子は、collection を同じ中身に戻しても別の hash になり、collection だけなら同じ hash に戻ること</summary>
    [Test]
    public async Task Enumerators_invalidated_by_a_restored_change_hash_differently()
    {
        (string Kind, object Collection, object Enumerator, Action Refill)[] cursors =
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

    /// <summary>対象とテストの object の中身と library の object の中身を、どちらがどちらを抱えていても別の hash に分けること</summary>
    [Test]
    public async Task Contents_belong_to_the_side_that_defined_the_object()
    {
        var inner = new ProgramNode();
        var library = new LibraryNode { Held = { inner } };
        var entries = new List<object> { library, new ProgramNode() };
        var program = new ProgramNode { Held = entries };
        var owners = new Dictionary<Type, StateOwner?>
        {
            [typeof(ProgramNode)] = StateOwner.Program,
            [typeof(LibraryNode)] = StateOwner.Library,
        };
        var hash = new GraphHash(type => owners.GetValueOrDefault(type));

        foreach (
            var (root, owner) in new[]
            {
                ((object)program, StateOwner.Program),
                (library, StateOwner.Library),
            }
        )
        {
            var before = Of(hash, root, owner);
            library.Held.Insert(0, new object());
            var cached = Of(hash, root, owner);
            library.Held.RemoveAt(0);
            inner.Value++;
            var written = Of(hash, root, owner);
            inner.Value--;

            await Assert.That(cached.Program).IsEqualTo(before.Program);
            await Assert.That(cached.Library).IsNotEqualTo(before.Library);
            await Assert.That(written.Program).IsNotEqualTo(before.Program);
            await Assert.That(written.Library).IsEqualTo(before.Library);
        }

        var complete = Of(hash, program);
        entries.Remove(library);

        await Assert.That(Of(hash, program).Program).IsNotEqualTo(complete.Program);
        await Assert
            .That(Of(hash, new LibraryNode(), StateOwner.Library).Program)
            .IsEqualTo(GraphHash.Nothing);
    }

    /// <summary>一つの根だけの採取</summary>
    /// <param name="hash">採る hash</param>
    /// <param name="root">根の値</param>
    /// <param name="owner">根を持つ側</param>
    /// <returns>その根の hash</returns>
    internal static RootHash Of(
        GraphHash hash,
        object root,
        StateOwner owner = StateOwner.Program
    ) => hash.Take([new GraphRoot(root, owner)])[0];

    /// <summary>中身を一度入れた collection と、その列挙子と、同じ中身に入れ直す操作</summary>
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

    /// <summary>最後から最初へ戻る、object の列</summary>
    private static ProgramNode[] Chain(int length)
    {
        var nodes = Enumerable.Range(0, length).Select(_ => new ProgramNode()).ToArray();
        for (var i = 0; i < length; i++)
        {
            nodes[i].Held = nodes[(i + 1) % length];
        }

        return nodes;
    }

    /// <summary>対象とテストの object</summary>
    private sealed class ProgramNode
    {
        /// <summary>数値の状態</summary>
        internal int Value;

        /// <summary>抱える object</summary>
        internal object? Held;
    }

    /// <summary>library の object</summary>
    private sealed class LibraryNode
    {
        /// <summary>抱える object</summary>
        internal List<object> Held { get; } = new(4);
    }

    /// <summary>列挙子を struct のまま抱える object</summary>
    private sealed class EnumeratorSlot
    {
        /// <summary>作った列挙子</summary>
        internal List<int>.Enumerator Walking;

        /// <summary>何も列挙しない既定値の列挙子</summary>
        internal List<int>.Enumerator Idle;
    }

    /// <summary>参照と数値を持つ struct</summary>
    private struct Pair
    {
        /// <summary>参照の field</summary>
        internal string? Text;

        /// <summary>単精度の field</summary>
        internal float Weight;
    }

    /// <summary>非公開の field を持つ基底</summary>
    private abstract class Sealed
    {
        /// <summary>派生からは見えない field に置く状態</summary>
        internal int Seal { get; set; }
    }

    /// <summary>値の置き方を集めた object</summary>
    private sealed class Holder : Sealed
    {
        internal double Ratio;
        internal decimal Price;
        internal int? Limit;
        internal object? Item;
        internal Pair Pair;
        internal InlineArray3<int> Slots;
        internal int[,] Table = new int[2, 3];
        internal Func<int>? Compute;
        internal readonly DayOfWeek[] Days = new DayOfWeek[2];
        internal readonly Pair[] Pairs = new Pair[2];
        internal readonly string?[,] Grid = new string?[2, 3];
        internal readonly List<string> Names = new(4) { "a" };
        internal readonly Func<int>[] Methods = [Constant(1), Constant(2)];

        /// <summary>実行時に生成した、定数を返す method</summary>
        private static Func<int> Constant(int value)
        {
            var method = new DynamicMethod("Constant", typeof(int), []);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4, value);
            il.Emit(OpCodes.Ret);
            return method.CreateDelegate<Func<int>>();
        }
    }
}
