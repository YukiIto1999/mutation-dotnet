using System.Collections;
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
    /// <summary>標準の collection が変更のたびに進める番号の field の、読まない名前</summary>
    private const string ChangeCount = "_version";

    /// <summary>一つの型が宣言する instance field の探し方</summary>
    [SuppressMessage(
        "Major Vulnerability",
        "S3011:Reflection should not be used to increase accessibility",
        Justification = "テストが書き換え得る非公開の状態を読むことが指紋の目的で、値は hash にするだけで書き換えない"
    )]
    private const BindingFlags Declared =
        BindingFlags.Instance
        | BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.DeclaredOnly;

    /// <summary>数値と列挙値の受け取り</summary>
    private static readonly MethodInfo Scalar = Method(typeof(GraphHash), nameof(GraphHash.Scalar));

    /// <summary>参照の受け取り</summary>
    private static readonly MethodInfo Reference = Method(
        typeof(GraphHash),
        nameof(GraphHash.Reference)
    );

    /// <summary>列挙子が無効になったかの受け取り</summary>
    private static readonly MethodInfo Stale = Method(typeof(GraphReaders), nameof(MixStale));

    /// <summary>配列の次元ごとの長さの受け取り</summary>
    private static readonly MethodInfo Lengths = Method(
        typeof(GraphHash),
        nameof(GraphHash.Lengths)
    );

    /// <summary>単精度の値のビット列</summary>
    private static readonly MethodInfo SingleBits = Method(
        typeof(BitConverter),
        nameof(BitConverter.SingleToInt32Bits)
    );

    /// <summary>倍精度の値のビット列</summary>
    private static readonly MethodInfo DoubleBits = Method(
        typeof(BitConverter),
        nameof(BitConverter.DoubleToInt64Bits)
    );

    /// <summary>配列の先頭の要素の番地。次元の数によらない</summary>
    private static readonly MethodInfo Elements = typeof(MemoryMarshal).GetMethod(
        nameof(MemoryMarshal.GetArrayDataReference),
        0,
        [typeof(Array)]
    )!;

    /// <summary>配列の全次元の要素の数</summary>
    private static readonly MethodInfo Length = typeof(Array)
        .GetProperty(nameof(Array.Length))!
        .GetMethod!;

    /// <summary>型の中身を読む手続きの生成</summary>
    /// <param name="type">object の実際の型</param>
    /// <returns>値と参照を読む順が型ごとに決まった手続き</returns>
    internal static GraphReader For(Type type)
    {
        var method = new DynamicMethod(
            $"Read {type.Name}",
            null,
            [typeof(object), typeof(GraphHash)],
            typeof(GraphReaders).Module,
            skipVisibility: true
        );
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
            Members(il, type, () => il.Emit(OpCodes.Ldarg_0));
        }

        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<GraphReader>();
    }

    /// <summary>field を持つ型の全 field と、列挙子なら collection に対する位置の読み取り</summary>
    /// <param name="il">書き出し先</param>
    /// <param name="type">field を持つ型</param>
    /// <param name="holder">値の参照か番地を積む命令の書き出し</param>
    private static void Members(ILGenerator il, Type type, Action holder)
    {
        foreach (var (field, held) in Fields(type))
        {
            holder();
            il.Emit(OpCodes.Ldflda, field);
            Value(il, held);
        }

        if (Cursor(type) is { } cursor)
        {
            Position(il, cursor, holder);
        }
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
            Members(il, type, () => il.Emit(OpCodes.Ldloc, place));
        }
    }

    /// <summary>標準の collection の列挙子が、作った後の collection の変更で無効になったかの読み取り</summary>
    private static void Position(
        ILGenerator il,
        (FieldInfo Collection, FieldInfo Version) cursor,
        Action holder
    )
    {
        foreach (var field in new[] { cursor.Collection, cursor.Version })
        {
            holder();
            il.Emit(OpCodes.Ldfld, field);
        }

        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, Stale);
    }

    /// <summary>標準の collection の列挙子が持つ、列挙する collection と、作ったときの変更の番号。列挙子でなければ不在</summary>
    /// <remarks>
    /// 作った後に collection が変わった列挙子は次の移動で例外を投げるので、collection が同じ中身に戻っても同じ状態ではない
    /// collection は、列挙子を入れ子に持つ型の field を選ぶ。SortedSet の列挙子は、番号を持つ Stack も抱えるからである
    /// </remarks>
    private static (FieldInfo Collection, FieldInfo Version)? Cursor(Type type)
    {
        if (!Standard(type) || !typeof(IEnumerator).IsAssignableFrom(type))
        {
            return null;
        }

        var fields = type.GetFields(Declared);
        var counted = Array.FindAll(
            fields,
            field => !field.FieldType.IsValueType && VersionOf(field.FieldType) is not null
        );
        return
            Array.Find(
                fields,
                field =>
                    field.Name.EndsWith("ersion", StringComparison.Ordinal)
                    && field.FieldType == typeof(int)
            )
                is { } version
            && (
                Array.Find(counted, field => Encloses(field.FieldType, type))
                ?? counted.FirstOrDefault()
            )
                is { } collection
            ? (collection, version)
            : null;
    }

    /// <summary>入れ子の型を、外側の型が中に宣言しているか</summary>
    private static bool Encloses(Type outer, Type inner) =>
        inner.DeclaringType is { } declaring
        && (
            declaring == (outer.IsGenericType ? outer.GetGenericTypeDefinition() : outer)
            || Encloses(outer, declaring)
        );

    /// <summary>標準の collection が変更のたびに進める番号の field。番号を持たない型では不在</summary>
    /// <remarks>派生した型は基底の番号を使う。名前は型によって下線の有無が違う</remarks>
    private static FieldInfo? VersionOf(Type? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (
                Standard(type)
                && Array.Find(
                    type.GetFields(Declared),
                    field =>
                        field.Name is ChangeCount or "version" && field.FieldType == typeof(int)
                )
                    is { } version
            )
            {
                return version;
            }
        }

        return null;
    }

    /// <summary>標準の collection の型か</summary>
    private static bool Standard(Type type) =>
        type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true;

    /// <summary>列挙子が無効になったかの混ぜ合わせ。生成した読み取りから呼ぶ</summary>
    /// <param name="collection">列挙する collection。既定値の列挙子では不在</param>
    /// <param name="version">列挙子を作ったときの変更の番号</param>
    /// <param name="graph">混ぜる先</param>
    internal static void MixStale(object? collection, int version, GraphHash graph) =>
        GraphHash.Scalar(
            collection is not null
            && VersionOf(collection.GetType())?.GetValue(collection) is int current
            && current != version
                ? 1UL
                : 0UL,
            graph
        );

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
    /// <remarks>
    /// 標準の collection が変更のたびに進める番号は、作ってある列挙子を無効にするためだけの値なので、同じ中身に戻った collection を同じとみなすために外す。無効になったかは列挙子の側で読む
    /// 下線の無い名前の番号は外さない。SortedSet の部分集合の view は、元の集合の番号を次に触れるまで写さないからである
    /// </remarks>
    private static IEnumerable<(FieldInfo Field, Type Type)> Fields(Type type)
    {
        for (
            var current = type;
            current is not null && current != typeof(object);
            current = current.BaseType
        )
        {
            var counted = Standard(current);
            foreach (var field in current.GetFields(Declared))
            {
                if (!(counted && field.Name == ChangeCount) && TypeOf(field) is { } held)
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
        catch (Exception failure)
            when (failure is TypeLoadException or IOException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>手続きから呼ぶ静的な method</summary>
    [SuppressMessage(
        "Major Vulnerability",
        "S3011:Reflection should not be used to increase accessibility",
        Justification = "この assembly の内部の method を指す"
    )]
    private static MethodInfo Method(Type owner, string name) =>
        owner.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
}
