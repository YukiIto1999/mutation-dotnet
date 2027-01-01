using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

namespace Mutation.Worker;

public sealed partial class GraphHash
{
    /// <summary>派生も含めて同一性で表す型</summary>
    private static readonly Type[] OpaqueTypes =
    [
        typeof(MemberInfo),
        typeof(Assembly),
        typeof(Module),
        typeof(ParameterInfo),
        typeof(Thread),
        typeof(SafeHandle),
        typeof(WaitHandle),
        typeof(ExecutionContext),
        typeof(SynchronizationContext),
        typeof(TaskScheduler),
        typeof(CultureInfo),
        typeof(System.Text.Encoding),
        typeof(TimeZoneInfo),
        typeof(WeakReference),
        typeof(StringComparer),
        typeof(AssemblyLoadContext),
        typeof(Regex),
    ];

    /// <summary>delegate の呼び出し先と捕捉した object</summary>
    private void Callback(Delegate callback)
    {
        foreach (var part in callback.GetInvocationList())
        {
            // 実行時に生成した method は metadata を持たないので method の同一性による表現
            var method = part.Method;
            Scalar(
                method.HasMetadataToken()
                    ? ((ulong)(uint)method.MetadataToken << 32)
                        ^ (ulong)RuntimeHelpers.GetHashCode(method.Module)
                    : (ulong)RuntimeHelpers.GetHashCode(method),
                this
            );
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

        if (type == typeof(string))
        {
            return new Shape(Form.Content, null, null);
        }

        var numbers =
            type.IsArray
            && type.GetElementType() is { } element
            && (element.IsPrimitive || element.IsEnum);
        return new Shape(Form.Content, ownerOf(type), numbers ? Numbers : GraphReaders.For(type));
    }

    /// <summary>数値の配列の長さと要素のバイト列の混ぜ合わせ</summary>
    private static void Numbers(object item, GraphHash graph)
    {
        var array = (Array)item;
        Lengths(array, graph);
        ref var hash = ref graph.lane!.Of(graph.root).Hash;
        hash = StateHash.MixBytes(
            hash,
            MemoryMarshal.CreateReadOnlySpan(
                ref MemoryMarshal.GetArrayDataReference(array),
                Buffer.ByteLength(array)
            )
        );
    }

    /// <summary>
    /// 中身ではなく同一性で表す型かどうかの判定
    /// 同一性で表す型は実行基盤の資源と反映の情報と正規表現
    /// 箱に入った値は読むたびに別の object になるため同一性による表現の対象外
    /// </summary>
    /// <remarks>正規表現は作った後に意味が変わらず照合のたびに書き換わるのは作業用の runner の cache だけなので別の instance への差し替えだけを変化と判定</remarks>
    private static bool Opaque(Type type) =>
        !type.IsValueType
        && (
            Array.Exists(OpaqueTypes, opaque => opaque.IsAssignableFrom(type))
            || type.Namespace is "System.Reflection" or "System.Reflection.Emit"
            || type.FullName is { } name
                && (
                    name.StartsWith(
                        "System.Runtime.CompilerServices.ConditionalWeakTable",
                        StringComparison.Ordinal
                    ) || name.StartsWith("System.RuntimeType", StringComparison.Ordinal)
                )
        );

    /// <summary>object の表し方</summary>
    private enum Form
    {
        /// <summary>中身の読み取り</summary>
        Content,

        /// <summary>同一性による表現</summary>
        Identity,

        /// <summary>同一性と完了の状態による表現</summary>
        Task,

        /// <summary>呼び出し先と捕捉した object による表現</summary>
        Callback,
    }

    /// <summary>型の扱い</summary>
    /// <param name="Form">object の表し方</param>
    /// <param name="Owner">
    /// 中身の持ち主
    /// 辿り着いた側の状態とみなす型と中身を読まない型では不在
    /// </param>
    /// <param name="Read">中身の読み取り(中身を読まない型では不在)</param>
    private sealed record Shape(Form Form, StateOwner? Owner, GraphReader? Read);
}
