using System.Reflection;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>
/// 証明付き共有実行で単位を走らせる順
/// 利用者が宣言した順を単位に取り込む処理
/// </summary>
/// <remarks>
/// 変異は通る単位を順にたどって最初の失敗で確定
/// 短い単位を先に走らせると多くの変異は長い単位の前に確定
/// 利用者が順を宣言したテストどうしは一つの単位に入り単位の中は基盤が自ら決める順で走行
/// 単位の間には宣言した順が無く選んだ順で全テストが成功した対照だけを根拠にするので単位の並びを変えても証明の根拠は不変
/// 一つの単位に掛かるのはテストの時間のほかに実行要求と状態の照合に掛かる固定の時間
/// 短い method どうしは test class の中で束ねて固定の時間を分け合う形
/// </remarks>
public static class WalkOrder
{
    /// <summary>
    /// 短い単位を束ねるときの所要時間の合計の上限
    /// 実行要求と状態の照合に掛かる固定の時間 (実測で数十 ms) と同じ桁に設定
    /// </summary>
    public const double PackMs = 100;

    /// <summary>順を宣言した範囲の名前(全テストを一つの単位に集約)</summary>
    public const string Whole = "whole";

    /// <summary>テストを単位にまとめて所要時間の合計が短い順に並べる処理</summary>
    /// <remarks>
    /// 基盤が続けて走らせる範囲は並べ替え後も続けて実行
    /// 間にほかの範囲のテストを挟むと範囲の途中の状態を基盤のどの順でも起きない形で見せることになりそこでの失敗を検出と取り違え
    /// 所要時間の無い要求は並べ替えた順で失敗した対照の採り直しなので束ねられる最大の単位を要求の順に配置
    /// </remarks>
    /// <param name="request">走らせるテストと所要時間</param>
    /// <param name="keys">テストの属する単位と範囲</param>
    /// <returns>
    /// 走らせる順の単位
    /// 所要時間が同じか不在なら要求での最初の出現の順
    /// 単位の中は要求の順
    /// </returns>
    public static IReadOnlyList<IReadOnlyList<string>> Arrange(
        WorkerRequest.SerialControl request,
        UnitKeys keys
    )
    {
        var ids = request.TestIds;
        Func<string, string>[] levels = [.. keys.Blocks, id => id];
        var units = Enumerable
            .Range(0, ids.Count)
            .GroupBy(position => keys.Range(ids[position]), StringComparer.Ordinal)
            .SelectMany(Pack);
        return
        [
            .. Sort(units, 0)
                .Select(unit => (IReadOnlyList<string>)[.. unit.Select(position => ids[position])]),
        ];

        double Cost(IEnumerable<int> positions) =>
            request.CostsMs is { } costs ? positions.Sum(position => costs[position]) : 0;

        IEnumerable<int[]> Pack(IEnumerable<int> range)
        {
            var blocks = range
                .GroupBy(position => keys.Innermost(ids[position]), StringComparer.Ordinal)
                .ToLookup(block => Cost(block) <= PackMs);
            return Bundle(blocks[true], Cost)
                .Concat(
                    blocks[false]
                        .SelectMany(block =>
                            Bundle(
                                block.GroupBy(
                                    position => keys.Unit(ids[position]),
                                    StringComparer.Ordinal
                                ),
                                Cost
                            )
                        )
                );
        }

        IEnumerable<int[]> Sort(IEnumerable<int[]> parts, int level) =>
            level == levels.Length
                ? parts
                : parts
                    .GroupBy(unit => levels[level](ids[unit[0]]), StringComparer.Ordinal)
                    .OrderBy(block => block.Sum(Cost))
                    .ThenBy(block => block.Min(unit => unit[0]))
                    .SelectMany(block => Sort(block, level + 1));
    }

    /// <summary>所要時間の短い部分から順に合計が上限を超えない限り一つに束ねた単位</summary>
    /// <param name="parts">束ねる部分(各部分は要求での位置の集まり)</param>
    /// <param name="cost">位置の集まりの所要時間の合計</param>
    /// <returns>束ねた単位(単位の中は要求での位置の順)</returns>
    private static IEnumerable<int[]> Bundle(
        IEnumerable<IEnumerable<int>> parts,
        Func<IEnumerable<int>, double> cost
    )
    {
        List<int> pack = [];
        var total = 0.0;
        foreach (
            var (part, ms) in parts.Select(part => (part, Ms: cost(part))).OrderBy(part => part.Ms)
        )
        {
            if (pack.Count > 0 && total + ms > PackMs)
            {
                yield return [.. pack.Order()];
                pack = [];
                total = 0;
            }

            pack.AddRange(part);
            total += ms;
        }

        if (pack.Count > 0)
        {
            yield return [.. pack.Order()];
        }
    }

    /// <summary>順を宣言した範囲を共有する単位の併合</summary>
    /// <remarks>二つの範囲に属するテストが両方の範囲を一つの単位につなぐため併合は推移的に閉じた形</remarks>
    /// <param name="ids">走らせるテストの一意識別子</param>
    /// <param name="key">一意識別子から fixture の寿命で決めた単位の名前への対応</param>
    /// <param name="scopes">一意識別子から範囲の名前への対応(順を宣言した範囲のうちテストが属するもの)</param>
    /// <returns>
    /// 一意識別子から併合した単位の名前への対応
    /// 同じ単位か同じ範囲に属するテストには同じ名前
    /// </returns>
    public static Func<string, string> Merge(
        IReadOnlyList<string> ids,
        Func<string, string> key,
        Func<string, IEnumerable<string>> scopes
    )
    {
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var unit = Root(parents, "unit " + key(id));
            foreach (var scope in scopes(id))
            {
                var other = Root(parents, "scope " + scope);
                if (other != unit)
                {
                    parents[unit] = other;
                    unit = other;
                }
            }
        }

        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            merged[id] = Root(parents, "unit " + key(id));
        }

        return id => merged[id];
    }

    /// <summary>属性の型かその基底の型が指定の完全名を持つかの判定</summary>
    /// <param name="attribute">調べる属性</param>
    /// <param name="fullName">基盤の属性の型の完全名</param>
    /// <returns>基盤の属性かそれから派生した属性なら真</returns>
    public static bool Is(CustomAttributeData attribute, string fullName)
    {
        for (Type? type = attribute.AttributeType; type is not null; type = type.BaseType)
        {
            if (type.FullName == fullName)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>型とその基底の型の属性</summary>
    /// <param name="type">調べる型</param>
    /// <returns>型の宣言の属性(基底から継承しうる属性も対象)</returns>
    public static IEnumerable<CustomAttributeData> Attributes(Type type)
    {
        for (
            Type? current = type;
            current is not null && current != typeof(object);
            current = current.BaseType
        )
        {
            foreach (var attribute in current.CustomAttributes)
            {
                yield return attribute;
            }
        }
    }

    /// <summary>
    /// 併合の木の根
    /// たどった節は根へ直につなぎ直し
    /// </summary>
    private static string Root(Dictionary<string, string> parents, string node)
    {
        var root = node;
        while (parents.TryGetValue(root, out var parent))
        {
            root = parent;
        }

        while (node != root)
        {
            var next = parents[node];
            parents[node] = root;
            node = next;
        }

        return root;
    }
}
