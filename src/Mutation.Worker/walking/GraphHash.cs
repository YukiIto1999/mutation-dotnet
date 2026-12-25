using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

namespace Mutation.Worker;

/// <summary>object の中身を誰の状態とみなすか</summary>
public enum StateOwner
{
    /// <summary>対象とテスト</summary>
    Program,

    /// <summary>第三者の library</summary>
    Library,
}

/// <summary>一つの根から辿れる状態の hash を、状態の持ち主で分けたもの</summary>
/// <param name="Program">対象とテストの状態の hash</param>
/// <param name="Library">第三者の library の状態の hash</param>
public readonly record struct RootHash(ulong Program, ulong Library);

/// <summary>根から辿れる object graph の構造による hash</summary>
/// <remarks>
/// 同じ process の中の照合にだけ使うので、識別子に当たる object は identity の hash で表す
/// object の中身は、型を定義した側の状態とみなす。collection のような標準の型と配列は、先にそれを抱えていた側の状態とみなす
/// 二度目に辿り着いた object は、同じ持ち主の側から辿った順の番号で表し、graph の形を hash に含める。番号を持ち主ごとに振るので、library の cache が伸び縮みしても対象とテストの hash は変わらない
/// 辿る object の数に上限を設け、超えたら上限に達したことだけを hash に残す
/// </remarks>
/// <param name="ownerOf">型を定義した側。抱える側の状態とみなす型では不在</param>
public sealed class GraphHash(Func<Type, StateOwner?> ownerOf)
{
    /// <summary>その持ち主の状態を何も持たない根の hash</summary>
    public const ulong Nothing = StateHash.Offset;

    /// <summary>一つの根で辿る object の上限</summary>
    private const int NodeBudget = 2_000_000;

    /// <summary>型ごとの扱い</summary>
    private readonly Dictionary<Type, Shape> shapes = [];

    /// <summary>辿った object</summary>
    private readonly VisitedObjects visited = new();

    /// <summary>対象とテストの状態</summary>
    private readonly Lane program = new(StateOwner.Program);

    /// <summary>第三者の library の状態</summary>
    private readonly Lane library = new(StateOwner.Library);

    /// <summary>今読んでいる object の持ち主の側</summary>
    private Lane? lane;

    /// <summary>根の値の hash。根を持つ側の状態を辿り終えてから、もう一方の側の状態を辿る</summary>
    /// <param name="root">static field の値</param>
    /// <param name="owner">static field を持つ assembly の側</param>
    /// <returns>持ち主で分けた graph の構造の hash</returns>
    public RootHash Of(object? root, StateOwner owner)
    {
        program.Hash = Nothing;
        library.Hash = Nothing;
        visited.Restart();
        lane = LaneOf(owner);
        Reference(root, this);
        while (program.Pending.Count + library.Pending.Count > 0)
        {
            if (lane.Pending.Count == 0)
            {
                lane = lane == program ? library : program;
            }

            if (visited.Count > NodeBudget)
            {
                program.Pending.Clear();
                library.Pending.Clear();
                Scalar(0xdeadbeef, this);
                break;
            }

            var (item, shape) = lane.Pending.Pop();
            shape.Read!(item, this);
        }

        return new RootHash(program.Hash, library.Hash);
    }

    /// <summary>辿った object への参照の解放</summary>
    internal void Release() => visited.Release();

    /// <summary>数値と列挙値の混ぜ合わせ。生成した読み取りから呼ぶ</summary>
    /// <param name="value">値のビット列</param>
    /// <param name="graph">混ぜる先</param>
    internal static void Scalar(ulong value, GraphHash graph) => graph.lane!.Mix(value);

    /// <summary>参照の混ぜ合わせ。中身を持つ object は後で読むために積む。生成した読み取りから呼ぶ</summary>
    /// <param name="item">参照先</param>
    /// <param name="graph">混ぜる先</param>
    internal static void Reference(object? item, GraphHash graph)
    {
        if (item is null)
        {
            Scalar(1, graph);
        }
        else if (item is string text)
        {
            graph.lane!.Hash = StateHash.MixString(graph.lane.Hash, text);
        }
        else
        {
            graph.Reach(item, graph.lane!);
        }
    }

    /// <summary>配列の次元ごとの長さの混ぜ合わせ。生成した読み取りから呼ぶ</summary>
    /// <param name="array">配列</param>
    /// <param name="graph">混ぜる先</param>
    internal static void Lengths(Array array, GraphHash graph)
    {
        for (var dimension = 0; dimension < array.Rank; dimension++)
        {
            Scalar((ulong)array.GetLength(dimension), graph);
        }
    }

    /// <summary>文字列でない object の型と、同一性か辿った順の番号の混ぜ合わせ</summary>
    private void Reach(object item, Lane from)
    {
        var type = item.GetType();
        if (!shapes.TryGetValue(type, out var shape))
        {
            shapes[type] = shape = ShapeOf(type);
        }

        from.Mix((ulong)type.TypeHandle.Value);
        switch (shape.Form)
        {
            case Form.Identity:
                from.Mix((ulong)RuntimeHelpers.GetHashCode(item));
                break;
            case Form.Task:
                from.Mix((ulong)RuntimeHelpers.GetHashCode(item));
                from.Mix((ulong)((Task)item).Status);
                break;
            case Form.Callback:
                Callback((Delegate)item);
                break;
            default:
                var first = visited.Add(item, from.Owner, out var order);
                from.Mix((ulong)order);
                if (first)
                {
                    Hold(item, shape, from);
                }

                break;
        }
    }

    /// <summary>初めて辿った object を、中身の持ち主の側で読むための積み込み</summary>
    private void Hold(object item, Shape shape, Lane from)
    {
        var to = shape.Owner is { } owner ? LaneOf(owner) : from;
        if (to != from)
        {
            to.Mix((ulong)item.GetType().TypeHandle.Value);
        }

        to.Pending.Push((item, shape));
    }

    /// <summary>持ち主の側</summary>
    private Lane LaneOf(StateOwner owner) => owner == StateOwner.Program ? program : library;

    /// <summary>delegate の呼び出し先と捕捉した object</summary>
    private void Callback(Delegate callback)
    {
        foreach (var part in callback.GetInvocationList())
        {
            // 実行時に生成した method は metadata を持たないので、method の同一性で表す
            var method = part.Method;
            Scalar(method.HasMetadataToken()
                ? ((ulong)(uint)method.MetadataToken << 32) ^ (ulong)RuntimeHelpers.GetHashCode(method.Module)
                : (ulong)RuntimeHelpers.GetHashCode(method), this);
            Reference(part.Target, this);
        }
    }

    /// <summary>型の扱い</summary>
    private Shape ShapeOf(Type type)
    {
        if (typeof(Delegate).IsAssignableFrom(type))
        {
            return new Shape(Form.Callback, null, null);
        }

        if (typeof(Task).IsAssignableFrom(type))
        {
            return new Shape(Form.Task, null, null);
        }

        if (Opaque(type))
        {
            return new Shape(Form.Identity, null, null);
        }

        var numbers = type.IsArray && type.GetElementType() is { } element && (element.IsPrimitive || element.IsEnum);
        return new Shape(Form.Content, ownerOf(type), numbers ? Numbers : GraphReaders.For(type));
    }

    /// <summary>数値の配列の長さと、要素のバイト列の混ぜ合わせ</summary>
    private static void Numbers(object item, GraphHash graph)
    {
        var array = (Array)item;
        Lengths(array, graph);
        graph.lane!.Hash = StateHash.MixBytes(graph.lane.Hash,
            MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(array), Buffer.ByteLength(array)));
    }

    /// <summary>中身ではなく同一性で表す型か。実行基盤の資源と反映の情報と、正規表現。箱に入った値は読むたびに別の object になるので、同一性では表さない</summary>
    /// <remarks>正規表現は作った後に意味が変わらず、照合のたびに書き換わるのは作業用の runner の cache だけなので、別の instance への差し替えだけを変化とみなす</remarks>
    private static bool Opaque(Type type) =>
        !type.IsValueType
        && (Array.Exists(OpaqueTypes, opaque => opaque.IsAssignableFrom(type))
            || type.Namespace is "System.Reflection" or "System.Reflection.Emit"
            || type.FullName is { } name
                && (name.StartsWith("System.Runtime.CompilerServices.ConditionalWeakTable", StringComparison.Ordinal)
                    || name.StartsWith("System.RuntimeType", StringComparison.Ordinal)));

    /// <summary>派生も含めて同一性で表す型</summary>
    private static readonly Type[] OpaqueTypes =
    [
        typeof(MemberInfo), typeof(Assembly), typeof(Module), typeof(ParameterInfo), typeof(Thread), typeof(SafeHandle), typeof(WaitHandle),
        typeof(ExecutionContext), typeof(SynchronizationContext), typeof(TaskScheduler), typeof(CultureInfo), typeof(System.Text.Encoding),
        typeof(TimeZoneInfo), typeof(WeakReference), typeof(StringComparer), typeof(AssemblyLoadContext), typeof(Regex),
    ];

    /// <summary>object の表し方</summary>
    private enum Form
    {
        /// <summary>中身を読む</summary>
        Content,

        /// <summary>同一性で表す</summary>
        Identity,

        /// <summary>同一性と完了の状態で表す</summary>
        Task,

        /// <summary>呼び出し先と捕捉した object で表す</summary>
        Callback,
    }

    /// <summary>型の扱い</summary>
    /// <param name="Form">object の表し方</param>
    /// <param name="Owner">中身の持ち主。抱える側の状態とみなす型と、中身を読まない型では不在</param>
    /// <param name="Read">中身の読み取り。中身を読まない型では不在</param>
    private sealed record Shape(Form Form, StateOwner? Owner, GraphReader? Read);

    /// <summary>一方の持ち主の状態の走査</summary>
    /// <param name="owner">状態の持ち主</param>
    private sealed class Lane(StateOwner owner)
    {
        /// <summary>これまでに混ぜた hash</summary>
        internal ulong Hash { get; set; } = Nothing;

        /// <summary>状態の持ち主</summary>
        internal StateOwner Owner { get; } = owner;

        /// <summary>これから中身を読む object</summary>
        internal Stack<(object Item, Shape Shape)> Pending { get; } = new();

        /// <summary>値の混ぜ合わせ</summary>
        internal void Mix(ulong value) => Hash = StateHash.Mix(Hash, value);
    }
}
