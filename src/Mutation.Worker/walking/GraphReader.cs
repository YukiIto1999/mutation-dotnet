using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Mutation.Worker;

/// <summary>一つの object の中身を読み、値と参照を <see cref="GraphHash" /> に渡す手続き</summary>
/// <param name="item">読む object</param>
/// <param name="graph">値と参照の受け取り先</param>
internal delegate void GraphReader(object item, GraphHash graph);

/// <summary>型ごとの中身の読み取りの生成</summary>
/// <remarks>
/// 照合は一歩ごとに数十万の field を読む。反映で一つずつ読むと、値の箱詰めと struct の複写が照合の時間の大半を占めるので、型ごとに field の番地から直接読む手続きを生成する
/// struct は埋め込まれた場所で中の field まで開き、参照は受け取り先に渡す。pointer と、型を読み込めない field は読まない
/// </remarks>
internal static class GraphReaders
{
    /// <summary>数値と列挙値の受け取り</summary>
    private static readonly MethodInfo Scalar = Method(typeof(GraphHash), nameof(GraphHash.Scalar));

    /// <summary>参照の受け取り</summary>
    private static readonly MethodInfo Reference = Method(typeof(GraphHash), nameof(GraphHash.Reference));

    /// <summary>配列の次元ごとの長さの受け取り</summary>
    private static readonly MethodInfo Lengths = Method(typeof(GraphHash), nameof(GraphHash.Lengths));

    /// <summary>単精度の値のビット列</summary>
    private static readonly MethodInfo SingleBits = Method(typeof(BitConverter), nameof(BitConverter.SingleToInt32Bits));

    /// <summary>倍精度の値のビット列</summary>
    private static readonly MethodInfo DoubleBits = Method(typeof(BitConverter), nameof(BitConverter.DoubleToInt64Bits));

    /// <summary>配列の先頭の要素の番地。次元の数によらない</summary>
    private static readonly MethodInfo Elements = typeof(MemoryMarshal).GetMethod(nameof(MemoryMarshal.GetArrayDataReference), 0, [typeof(Array)])!;

    /// <summary>配列の全次元の要素の数</summary>
    private static readonly MethodInfo Length = typeof(Array).GetProperty(nameof(Array.Length))!.GetMethod!;

    /// <summary>型の中身を読む手続きの生成</summary>
    /// <param name="type">object の実際の型</param>
    /// <returns>値と参照を読む順が型ごとに決まった手続き</returns>
    internal static GraphReader For(Type type)
    {
        var method = new DynamicMethod($"Read {type.Name}", null, [typeof(object), typeof(GraphHash)], typeof(GraphReaders).Module, skipVisibility: true);
        var il = method.GetILGenerator();
        if (type.IsArray)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, Lengths);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, Elements);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, Length);
            Items(il, type.GetElementType()!);
        }
        else if (type.IsValueType)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Unbox, type);
            Value(il, type);
        }
        else
        {
            foreach (var (field, held) in Fields(type))
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldflda, field);
                Value(il, held);
            }
        }

        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<GraphReader>();
    }

    /// <summary>積まれた番地にある値の読み取り</summary>
    private static void Value(ILGenerator il, Type type)
    {
        if (type.IsPointer || type.IsFunctionPointer)
        {
            il.Emit(OpCodes.Pop);
        }
        else if (!type.IsValueType)
        {
            il.Emit(OpCodes.Ldind_Ref);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, Reference);
        }
        else if (type.IsPrimitive || type.IsEnum)
        {
            il.Emit(OpCodes.Ldobj, type);
            if (type == typeof(float) || type == typeof(double))
            {
                il.Emit(OpCodes.Call, type == typeof(float) ? SingleBits : DoubleBits);
            }

            il.Emit(OpCodes.Conv_U8);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, Scalar);
        }
        else if (type.GetCustomAttribute<InlineArrayAttribute>() is { } inline)
        {
            il.Emit(OpCodes.Ldc_I4, inline.Length);
            Items(il, Fields(type).Single().Type);
        }
        else
        {
            var place = il.DeclareLocal(type.MakeByRefType());
            il.Emit(OpCodes.Stloc, place);
            foreach (var (field, held) in Fields(type))
            {
                il.Emit(OpCodes.Ldloc, place);
                il.Emit(OpCodes.Ldflda, field);
                Value(il, held);
            }
        }
    }

    /// <summary>積まれた先頭の番地と個数の、連続した要素の読み取り</summary>
    private static void Items(ILGenerator il, Type element)
    {
        var left = il.DeclareLocal(typeof(int));
        var place = il.DeclareLocal(element.MakeByRefType());
        var next = il.DefineLabel();
        var check = il.DefineLabel();
        il.Emit(OpCodes.Stloc, left);
        il.Emit(OpCodes.Stloc, place);
        il.Emit(OpCodes.Br, check);
        il.MarkLabel(next);
        il.Emit(OpCodes.Ldloc, place);
        Value(il, element);
        il.Emit(OpCodes.Ldloc, place);
        il.Emit(OpCodes.Sizeof, element);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, place);
        il.Emit(OpCodes.Ldloc, left);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stloc, left);
        il.MarkLabel(check);
        il.Emit(OpCodes.Ldloc, left);
        il.Emit(OpCodes.Brtrue, next);
    }

    /// <summary>基底まで含めた instance field とその型</summary>
    /// <remarks>標準の collection が変更のたびに進める番号は、走査中の変更を見つけるためだけの値なので、同じ中身に戻った collection を同じとみなすために外す</remarks>
    [SuppressMessage("Major Vulnerability", "S3011:Reflection should not be used to increase accessibility",
        Justification = "テストが書き換え得る非公開の状態を読むことが指紋の目的で、値は hash にするだけで書き換えない")]
    private static IEnumerable<(FieldInfo Field, Type Type)> Fields(Type type)
    {
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            var counted = current.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true;
            foreach (var field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!(counted && field.Name == "_version") && TypeOf(field) is { } held)
                {
                    yield return (field, held);
                }
            }
        }
    }

    /// <summary>field の型。配備に無い assembly の型なら不在で、その field が値を持つことはない</summary>
    /// <param name="field">型を調べる field</param>
    /// <returns>読み込めた型</returns>
    internal static Type? TypeOf(FieldInfo field)
    {
        try
        {
            return field.FieldType;
        }
        catch (Exception failure) when (failure is TypeLoadException or IOException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>手続きから呼ぶ静的な method</summary>
    [SuppressMessage("Major Vulnerability", "S3011:Reflection should not be used to increase accessibility", Justification = "この assembly の内部の method を指す")]
    private static MethodInfo Method(Type owner, string name) =>
        owner.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
}
