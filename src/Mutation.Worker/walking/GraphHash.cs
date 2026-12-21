using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

namespace Mutation.Worker;

/// <summary>一つの根から辿れる object graph の構造による hash</summary>
/// <remarks>
/// 同じ process の中の照合にだけ使うので、識別子に当たる object は identity の hash で表す
/// 二度目に辿り着いた object は辿った順の番号で表し、graph の形を hash に含める
/// 辿る object の数に上限を設け、超えたら上限に達したことだけを hash に残す
/// </remarks>
internal sealed class GraphHash
{
    /// <summary>一つの根で辿る object の上限</summary>
    private const int NodeBudget = 2_000_000;

    /// <summary>型ごとの instance field の控え</summary>
    private readonly Dictionary<Type, FieldInfo[]> fields = [];

    /// <summary>辿った object と辿った順の番号</summary>
    private readonly Dictionary<object, int> seen = new(ReferenceEqualityComparer.Instance);

    /// <summary>これから辿る object</summary>
    private readonly Stack<object?> pending = new();

    /// <summary>一つの根の値の hash</summary>
    /// <param name="root">static field の値</param>
    /// <returns>graph の構造の hash</returns>
    internal ulong Of(object? root)
    {
        var hash = StateHash.Offset;
        seen.Clear();
        pending.Clear();
        pending.Push(root);
        while (pending.TryPop(out var item))
        {
            if (seen.Count > NodeBudget)
            {
                return StateHash.Mix(hash, 0xdeadbeef);
            }

            hash = Visit(hash, item);
        }

        return hash;
    }

    /// <summary>一つの object を hash に混ぜ、辿る先を積む</summary>
    private ulong Visit(ulong hash, object? item)
    {
        if (item is null)
        {
            return StateHash.Mix(hash, 1);
        }

        if (seen.TryGetValue(item, out var order))
        {
            return StateHash.Mix(hash, 0x5000_0000UL + (ulong)order);
        }

        seen[item] = seen.Count;
        var type = item.GetType();
        hash = StateHash.Mix(hash, (ulong)type.TypeHandle.Value);
        return item switch
        {
            string text => StateHash.MixBytes(hash, MemoryMarshal.AsBytes(text.AsSpan())),
            _ when Opaque(item) => StateHash.Mix(hash, (ulong)RuntimeHelpers.GetHashCode(item)),
            Task task => StateHash.Mix(StateHash.Mix(hash, (ulong)RuntimeHelpers.GetHashCode(task)), (ulong)task.Status),
            Delegate callback => Delegates(hash, callback),
            Array array => Elements(hash, array),
            _ when type.IsPrimitive || type.IsEnum => StateHash.Mix(hash, Bits(item)),
            _ => Members(hash, item, type),
        };
    }

    /// <summary>中身ではなく同一性で表す object か。実行基盤の資源と反映の情報と、正規表現</summary>
    /// <remarks>正規表現は作った後に意味が変わらず、照合のたびに書き換わるのは作業用の runner の cache だけなので、別の instance への差し替えだけを変化とみなす</remarks>
    private static bool Opaque(object item) =>
        item is Type or MemberInfo or Assembly or Module or ParameterInfo or Thread or SafeHandle or WaitHandle or ExecutionContext
            or SynchronizationContext or TaskScheduler or CultureInfo or System.Text.Encoding or TimeZoneInfo or WeakReference
            or StringComparer or AssemblyLoadContext or Regex
        || item.GetType().FullName is { } name
            && (name.StartsWith("System.Runtime.CompilerServices.ConditionalWeakTable", StringComparison.Ordinal)
                || name.StartsWith("System.Reflection.", StringComparison.Ordinal)
                || name.StartsWith("System.RuntimeType", StringComparison.Ordinal));

    /// <summary>delegate の呼び出し先と捕捉した object</summary>
    private ulong Delegates(ulong hash, Delegate callback)
    {
        foreach (var part in callback.GetInvocationList())
        {
            hash = StateHash.Mix(hash, ((ulong)(uint)part.Method.MetadataToken << 32) ^ (ulong)RuntimeHelpers.GetHashCode(part.Method.Module));
            pending.Push(part.Target);
        }

        return hash;
    }

    /// <summary>配列の長さと要素。数値の配列はバイト列で混ぜる</summary>
    private ulong Elements(ulong hash, Array array)
    {
        hash = StateHash.Mix(hash, (ulong)array.Length);
        var element = array.GetType().GetElementType()!;
        if (element.IsPrimitive)
        {
            return StateHash.MixBytes(hash, MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(array), Buffer.ByteLength(array)));
        }

        foreach (var item in array)
        {
            pending.Push(item);
        }

        return hash;
    }

    /// <summary>instance field の値。数値はその場で混ぜ、object は積む</summary>
    private ulong Members(ulong hash, object item, Type type)
    {
        foreach (var field in FieldsOf(type))
        {
            var value = field.GetValue(item);
            if (value is not null && (value.GetType().IsPrimitive || value.GetType().IsEnum))
            {
                hash = StateHash.Mix(hash, Bits(value));
                continue;
            }

            pending.Push(value);
        }

        return hash;
    }

    /// <summary>基底まで含めた instance field。pointer と ref struct の field は読めないので外す</summary>
    [SuppressMessage("Major Vulnerability", "S3011:Reflection should not be used to increase accessibility",
        Justification = "テストが書き換え得る非公開の状態を読むことが指紋の目的で、値は hash にするだけで書き換えない")]
    private FieldInfo[] FieldsOf(Type type)
    {
        if (fields.TryGetValue(type, out var cached))
        {
            return cached;
        }

        var list = new List<FieldInfo>();
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            list.AddRange(current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(field => !field.FieldType.IsPointer && !field.FieldType.IsByRefLike));
        }

        return fields[type] = [.. list];
    }

    /// <summary>数値と列挙値のビット列</summary>
    private static ulong Bits(object value) => value switch
    {
        bool flag => flag ? 1UL : 0UL,
        char character => character,
        float single => BitConverter.SingleToUInt32Bits(single),
        double number => BitConverter.DoubleToUInt64Bits(number),
        nint pointer => (ulong)pointer,
        nuint pointer => pointer,
        ulong number => number,
        long number => (ulong)number,
        uint number => number,
        int number => (ulong)number,
        ushort number => number,
        short number => (ulong)number,
        byte number => number,
        sbyte number => (ulong)number,
        _ => (ulong)value.GetHashCode(),
    };
}
