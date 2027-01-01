using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Mutation.Worker;

/// <summary>
/// object の状態として読む instance field
/// 標準の collection の列挙子が無効になったかの判定
/// </summary>
/// <remarks>標準の collection が変更のたびに進める番号は中身でなく列挙子の側の状態として扱う値</remarks>
internal static class GraphFields
{
    /// <summary>標準の collection が変更のたびに進める番号を持つ field のうち読まないものの名前</summary>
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

    /// <summary>標準の collection の列挙子が持つ列挙対象の collection と列挙子を作ったときの変更の番号(列挙子でなければ不在)</summary>
    /// <remarks>
    /// 作った後に collection が変わった列挙子は次の移動で例外を投げるので collection が同じ中身に戻っても元とは異なる状態
    /// collection として選ぶのは列挙子を入れ子に持つ型の field
    /// この選択の理由は SortedSet の列挙子が番号を持つ Stack も抱えること
    /// </remarks>
    /// <param name="type">field を持つ型</param>
    /// <returns>列挙する collection の field と変更の番号の field</returns>
    internal static (FieldInfo Collection, FieldInfo Version)? Cursor(Type type)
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

    /// <summary>入れ子の型を外側の型が中に宣言しているかどうかの判定</summary>
    private static bool Encloses(Type outer, Type inner) =>
        inner.DeclaringType is { } declaring
        && (
            declaring == (outer.IsGenericType ? outer.GetGenericTypeDefinition() : outer)
            || Encloses(outer, declaring)
        );

    /// <summary>標準の collection が変更のたびに進める番号の field(番号を持たない型では不在)</summary>
    /// <remarks>
    /// 派生した型が使うのは基底の番号
    /// 名前に下線があるかどうかは型次第
    /// </remarks>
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

    /// <summary>列挙子が無効になったかの混ぜ合わせ(生成した読み取りからの呼び出し)</summary>
    /// <param name="collection">列挙する collection(既定値の列挙子では不在)</param>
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

    /// <summary>基底まで含めた instance field とその型</summary>
    /// <remarks>
    /// 標準の collection が変更のたびに進める番号は作ってある列挙子を無効にするためだけの値なので同じ中身に戻った collection を同じとみなすために外すもの
    /// 無効になったかは列挙子の側で読む情報
    /// 下線の無い名前の番号は外さずに残すもの
    /// 番号を外さない理由は SortedSet の部分集合の view が元の集合の番号を次に触れるまで写さないこと
    /// </remarks>
    /// <param name="type">field を持つ型</param>
    /// <returns>型を読み込めた field とその型</returns>
    internal static IEnumerable<(FieldInfo Field, Type Type)> Fields(Type type)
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
                if (
                    !(counted && field.Name == ChangeCount)
                    && GraphReaders.TypeOf(field) is { } held
                )
                {
                    yield return (field, held);
                }
            }
        }
    }
}
