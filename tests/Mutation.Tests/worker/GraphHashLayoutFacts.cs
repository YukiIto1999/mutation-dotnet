extern alias mutationWorker;

using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using mutationWorker::Mutation.Worker;
using TUnit.Core;
using static Mutation.Tests.GraphHashFacts;

namespace Mutation.Tests;

/// <summary>値の置き方ごとに書き換えと書き戻しを hash が見分ける検査</summary>
public sealed class GraphHashLayoutFacts
{
    /// <summary>値がどの形で置かれていても書き換えれば hash が変わり書き戻せば元の hash に戻ること</summary>
    [Test]
    public async Task Every_layout_is_read_and_restored_values_hash_the_same()
    {
        var layouts = Layouts();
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

    /// <summary>値の置き方ごとにまとめた根・値を書き換える操作・値を書き戻す操作</summary>
    /// <returns>置き方の名前と根と二つの操作の組の列</returns>
    private static (string Layout, object Root, Action Change, Action Restore)[] Layouts()
    {
        var holder = new Holder();
        (string Layout, object Root, Action Change, Action Restore)[] layouts =
        [
            .. FieldLayouts(holder),
            .. ReachedLayouts(holder),
        ];
        return layouts;
    }

    /// <summary>object の field へ直に置いた値を書き換える操作と書き戻す操作</summary>
    /// <param name="holder">値を置く object</param>
    /// <returns>置き方の名前と根と二つの操作の組の列</returns>
    private static (string Layout, object Root, Action Change, Action Restore)[] FieldLayouts(
        Holder holder
    ) =>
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
        ];

    /// <summary>配列・list・delegate・object の列を辿って届く値を書き換える操作と書き戻す操作</summary>
    /// <param name="holder">値を置く object</param>
    /// <returns>置き方の名前と根と二つの操作の組の列</returns>
    private static (string Layout, object Root, Action Change, Action Restore)[] ReachedLayouts(
        Holder holder
    )
    {
        var chain = Chain(2_000);
        (string Layout, object Root, Action Change, Action Restore)[] layouts =
        [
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
        return layouts;
    }

    /// <summary>最後から最初へ戻る object の列</summary>
    private static ProgramNode[] Chain(int length)
    {
        var nodes = Enumerable.Range(0, length).Select(_ => new ProgramNode()).ToArray();
        for (var i = 0; i < length; i++)
        {
            nodes[i].Held = nodes[(i + 1) % length];
        }

        return nodes;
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

        /// <summary>定数を返すように実行時に生成した method</summary>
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
