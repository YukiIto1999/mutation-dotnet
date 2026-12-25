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
            ("string in a struct", holder, () => holder.Pair.Text = "b", () => holder.Pair.Text = null),
            ("inline array", holder, () => holder.Slots[2] = 7, () => holder.Slots = new InlineArray3<int>()),
            ("private field of a base type", holder, () => holder.Seal += 3, () => holder.Seal = 0),
            ("enum array", holder.Days, () => holder.Days[1] = DayOfWeek.Friday, () => holder.Days[1] = DayOfWeek.Sunday),
            ("struct array", holder.Pairs, () => holder.Pairs[1].Weight = 1.5f, () => holder.Pairs[1].Weight = 0),
            ("two-dimensional array", holder.Grid, () => holder.Grid[1, 2] = "x", () => holder.Grid[1, 2] = null),
            ("array dimensions", holder, () => holder.Table = new int[3, 2], () => holder.Table = new int[2, 3]),
            ("list with spare capacity", holder.Names, () => holder.Names.Add("b"), () => holder.Names.RemoveRange(1, holder.Names.Count - 1)),
            ("runtime method", holder, () => holder.Compute = holder.Methods[1], () => holder.Compute = holder.Methods[0]),
            ("long chain", chain[0], () => chain[^1].Value = 1, () => chain[^1].Value = 0),
        ];
        var hash = new GraphHash(_ => null);

        var missed = new List<string>();
        foreach (var (layout, root, change, restore) in layouts)
        {
            restore();
            var before = hash.Of(root, StateOwner.Program);
            change();
            var changed = hash.Of(root, StateOwner.Program);
            restore();
            if (changed == before || hash.Of(root, StateOwner.Program) != before)
            {
                missed.Add(layout);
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
        var owners = new Dictionary<Type, StateOwner?> { [typeof(ProgramNode)] = StateOwner.Program, [typeof(LibraryNode)] = StateOwner.Library };
        var hash = new GraphHash(type => owners.GetValueOrDefault(type));

        foreach (var (root, owner) in new[] { ((object)program, StateOwner.Program), (library, StateOwner.Library) })
        {
            var before = hash.Of(root, owner);
            library.Held.Insert(0, new object());
            var cached = hash.Of(root, owner);
            library.Held.RemoveAt(0);
            inner.Value++;
            var written = hash.Of(root, owner);
            inner.Value--;

            await Assert.That(cached.Program).IsEqualTo(before.Program);
            await Assert.That(cached.Library).IsNotEqualTo(before.Library);
            await Assert.That(written.Program).IsNotEqualTo(before.Program);
            await Assert.That(written.Library).IsEqualTo(before.Library);
        }

        var complete = hash.Of(program, StateOwner.Program);
        entries.Remove(library);

        await Assert.That(hash.Of(program, StateOwner.Program).Program).IsNotEqualTo(complete.Program);
        await Assert.That(hash.Of(new LibraryNode(), StateOwner.Library).Program).IsEqualTo(GraphHash.Nothing);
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
