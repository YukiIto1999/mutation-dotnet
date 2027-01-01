using System.Runtime.CompilerServices;

namespace Mutation.Worker;

/// <summary>object の中身を誰の状態とみなすか</summary>
public enum StateOwner
{
    /// <summary>対象とテスト</summary>
    Program,

    /// <summary>第三者の library</summary>
    Library,
}

/// <summary>一つの根から辿れる状態の hash を状態の持ち主で分けたもの</summary>
/// <param name="Program">対象とテストの状態の hash</param>
/// <param name="Library">第三者の library の状態の hash</param>
public readonly record struct RootHash(ulong Program, ulong Library);

/// <summary>static field の値とそれを持つ assembly の側</summary>
/// <param name="Value">static field の値</param>
/// <param name="Owner">static field を持つ assembly の側</param>
public readonly record struct GraphRoot(object? Value, StateOwner Owner);

/// <summary>全ての根から辿れる object graph の構造による hash</summary>
/// <remarks>
/// 同じ process の中の照合にだけ使うので識別子に当たる object の表現は identity の hash
/// object の中身は型を定義した側の状態とみなすもの
/// collection のような標準の型と配列と文字列は辿り着いた側ごとに一度ずつ読みその側の状態とみなすもの
/// 側ごとに読む理由は library の cache が抱えているかどうかで対象とテストの状態の読み方が変わらないようにするため
/// 対象とテストの根から library の object を通らずに辿れるものを先に全て辿るのでその番号は library の状態とは独立
/// 参照を最初に辿り着いた根とその中の順の番号で表すので根をまたぐ共有も hash に現れる仕組み
/// 番号は側ごとに振るもの
/// library の根が別の library の根の先に読んだ object を指すときの表現は番号の代わりに同一性
/// 同一性で表す理由は cache が伸びるたびにそれと object を共有するだけの根まで変わったことにしないため
/// 対象とテストの根では共有する object を等価なものへ作り直すテストを変化とみなさないように番号のままの表現
/// library の側の番号は cache が伸び縮みするだけでずれるので対象とテストの hash には混ぜない値
/// 両方の側から辿り着いた object の番号の対応は library の hash に混ぜる情報
/// </remarks>
/// <param name="ownerOf">型を定義した側(辿り着いた側の状態とみなす型では不在)</param>
public sealed partial class GraphHash(Func<Type, StateOwner?> ownerOf)
{
    /// <summary>その持ち主の状態を何も持たない根の hash</summary>
    public const ulong Nothing = StateHash.Offset;

    /// <summary>一回の採取で辿る object の上限</summary>
    private const int NodeBudget = 2_000_000;

    /// <summary>型ごとの扱い</summary>
    private readonly Dictionary<Type, Shape> shapes = [];

    /// <summary>辿った object</summary>
    private readonly VisitedObjects visited = new();

    /// <summary>対象とテストの状態</summary>
    private readonly Lane program = new();

    /// <summary>第三者の library の状態</summary>
    private readonly Lane library = new();

    /// <summary>今読んでいる object の中身を読む側</summary>
    private Lane? lane;

    /// <summary>今読んでいる object に最初に辿り着いた根の位置</summary>
    private int root;

    /// <summary>上限を超えて辿り終えられなかった採取の数</summary>
    private ulong unfinished;

    /// <summary>全ての根の hash</summary>
    /// <remarks>辿る object が上限を超えたら残りの状態が変わったかを確かめられないので毎回違う hash にして対象とテストの状態の変化とみなす処理</remarks>
    /// <param name="roots">
    /// static field の値
    /// 前の採取と同じ位置が指すのは同じ field
    /// </param>
    /// <returns>根ごとに持ち主で分けた hash</returns>
    public RootHash[] Take(IReadOnlyList<GraphRoot> roots)
    {
        program.Begin(roots.Count);
        library.Begin(roots.Count);
        var complete =
            Drain(roots, StateOwner.Program, program)
            && Drain(library)
            && Drain(roots, StateOwner.Library, library);
        if (!complete)
        {
            Mix(program, ++unfinished);
        }

        visited.Clear();
        var hashes = new RootHash[roots.Count];
        for (var i = 0; i < hashes.Length; i++)
        {
            hashes[i] = new RootHash(program.Of(i).Hash, library.Of(i).Hash);
        }

        return hashes;
    }

    /// <summary>一方の側の根を一つずつ辿る処理(もう一方の側の中身は後回し)</summary>
    /// <returns>上限の中で辿り終えたか</returns>
    private bool Drain(IReadOnlyList<GraphRoot> roots, StateOwner owner, Lane from)
    {
        for (var i = 0; i < roots.Count; i++)
        {
            if (roots[i].Owner != owner)
            {
                continue;
            }

            lane = from;
            root = i;
            Reference(roots[i].Value, this);
            if (!Drain(from))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 積んだ object の中身の読み取り
    /// library の中身から対象とテストの object に辿り着いたときはその中身の読み取りが先
    /// </summary>
    /// <param name="until">積んだものを読み終えたら止まる側</param>
    /// <returns>上限の中で読み終えたか</returns>
    private bool Drain(Lane until)
    {
        while (program.Pending.Count > 0 || until.Pending.Count > 0)
        {
            if (visited.Count > NodeBudget)
            {
                program.Pending.Clear();
                library.Pending.Clear();
                return false;
            }

            lane = program.Pending.Count > 0 ? program : until;
            (var item, var shape, root) = lane.Pending.Pop();
            shape.Read!(item, this);
        }

        return true;
    }

    /// <summary>数値と列挙値の混ぜ合わせ(生成した読み取りからの呼び出し)</summary>
    /// <param name="value">値のビット列</param>
    /// <param name="graph">混ぜる先</param>
    internal static void Scalar(ulong value, GraphHash graph) => graph.Mix(graph.lane!, value);

    /// <summary>
    /// 参照の混ぜ合わせ
    /// 中身を持つ object は後で読むために積む対象
    /// 生成した読み取りからの呼び出し
    /// </summary>
    /// <param name="item">参照先</param>
    /// <param name="graph">混ぜる先</param>
    internal static void Reference(object? item, GraphHash graph)
    {
        if (item is null)
        {
            Scalar(1, graph);
        }
        else
        {
            graph.Reach(item, graph.lane!);
        }
    }

    /// <summary>配列の次元ごとの長さの混ぜ合わせ(生成した読み取りからの呼び出し)</summary>
    /// <param name="array">配列</param>
    /// <param name="graph">混ぜる先</param>
    internal static void Lengths(Array array, GraphHash graph)
    {
        for (var dimension = 0; dimension < array.Rank; dimension++)
        {
            Scalar((ulong)array.GetLength(dimension), graph);
        }
    }

    /// <summary>object の型に加えて同一性か番号を混ぜ合わせる処理</summary>
    private void Reach(object item, Lane from)
    {
        var type = item.GetType();
        if (!shapes.TryGetValue(type, out var shape))
        {
            shapes[type] = shape = ShapeOf(type);
        }

        Mix(from, (ulong)type.TypeHandle.Value);
        switch (shape.Form)
        {
            case Form.Identity:
                Mix(from, (ulong)RuntimeHelpers.GetHashCode(item));
                break;
            case Form.Task:
                Mix(from, (ulong)RuntimeHelpers.GetHashCode(item));
                Mix(from, (ulong)((Task)item).Status);
                break;
            case Form.Callback:
                Callback((Delegate)item);
                break;
            default:
                Number(item, shape, from);
                break;
        }
    }

    /// <summary>
    /// object の番号の混ぜ合わせ
    /// 中身を読む側がまだ読んでいなければその側での読み取り
    /// </summary>
    /// <remarks>
    /// 持ち主の決まった object に別の側から初めて辿り着いたときは持ち主の側の番号もその場で割り振り
    /// library の中身から辿り着いた対象とテストの object どうしの参照も対象とテストの hash に反映
    /// </remarks>
    private void Number(object item, Shape shape, Lane from)
    {
        ref var entry = ref visited.Visit(item);
        ref var number = ref NumberOf(ref entry, from);
        var arrived = number == 0;
        if (arrived)
        {
            number = Next(from);
        }

        Mix(
            from,
            from == library && number >> 32 != (ulong)root
                ? (ulong)RuntimeHelpers.GetHashCode(item)
                : number
        );
        var to = shape.Owner is { } owner ? LaneOf(owner) : from;
        var opened = arrived && to == from;
        if (to != from && NumberOf(ref entry, to) == 0)
        {
            NumberOf(ref entry, to) = Next(to);
            Mix(to, (ulong)item.GetType().TypeHandle.Value);
            opened = true;
        }

        if (
            arrived
            && NumberOf(ref entry, from == program ? library : program) is not 0 and var other
        )
        {
            Mix(library, other);
        }

        if (!opened)
        {
            return;
        }

        if (item is string text)
        {
            ref var hash = ref to.Of(root).Hash;
            hash = StateHash.MixString(hash, text);
        }
        else
        {
            to.Pending.Push((item, shape, root));
        }
    }

    /// <summary>今の根の hash への値の混ぜ合わせ</summary>
    private void Mix(Lane to, ulong value)
    {
        ref var hash = ref to.Of(root).Hash;
        hash = StateHash.Mix(hash, value);
    }

    /// <summary>今の根から辿り着いた次の object の番号</summary>
    private ulong Next(Lane from) => ((ulong)(uint)root << 32) | (uint)++from.Of(root).Count;

    /// <summary>一方の側での番号の置き場所</summary>
    private ref ulong NumberOf(ref VisitedObjects.Entry entry, Lane side)
    {
        if (side == program)
        {
            return ref entry.Program;
        }

        return ref entry.Library;
    }

    /// <summary>持ち主の側</summary>
    private Lane LaneOf(StateOwner owner) => owner == StateOwner.Program ? program : library;

    /// <summary>一方の持ち主の状態の走査</summary>
    private sealed class Lane
    {
        /// <summary>根ごとの経過</summary>
        private Progress[] roots = [];

        /// <summary>これから中身を読む object と最初に辿り着いた根の位置</summary>
        internal Stack<(object Item, Shape Shape, int Root)> Pending { get; } = new();

        /// <summary>採取の始まり</summary>
        /// <param name="count">根の数</param>
        internal void Begin(int count)
        {
            roots = new Progress[count];
            Array.Fill(roots, new Progress { Hash = Nothing });
        }

        /// <summary>一つの根の経過</summary>
        /// <param name="root">根の位置</param>
        internal ref Progress Of(int root) => ref roots[root];
    }

    /// <summary>一つの根における一方の持ち主の状態の経過</summary>
    private struct Progress
    {
        /// <summary>これまでに混ぜた hash</summary>
        internal ulong Hash;

        /// <summary>これまでに番号を振った object の数</summary>
        internal int Count;
    }
}
