using System.Text.Json;

namespace Mutation.Worker;

/// <summary>発見したテスト一件の素性</summary>
/// <param name="Uid">実行体が受け付けるテストの一意識別子</param>
/// <param name="DisplayName">テストの表示名</param>
public sealed record DiscoveredTest(string Uid, string DisplayName)
{
    /// <summary>テストを宣言した class の完全名(実行体が位置を報告しなければ不在)</summary>
    public string? Type { get; init; }

    /// <summary>テストの method の名前(実行体が位置を報告しなければ不在)</summary>
    public string? Method { get; init; }

    /// <summary>実行体が報告したテストの trait の key と value の組</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Traits { get; init; } = [];

    /// <summary>
    /// 発見の通知のテスト node 一件からの素性
    /// uid と表示名を報告しない node では空文字列
    /// </summary>
    /// <param name="node">group でないテストの node</param>
    internal static DiscoveredTest Read(JsonElement node)
    {
        var uid = node.TryGetProperty("uid", out var uidElement)
            ? uidElement.GetString() ?? ""
            : "";
        var name = node.TryGetProperty("display-name", out var displayName)
            ? displayName.GetString() ?? ""
            : "";
        return new DiscoveredTest(uid, name)
        {
            Type = TypeOf(node),
            Method = MethodOf(node),
            Traits = TraitsOf(node),
        };
    }

    /// <summary>node の test class の完全名(実行体が位置を報告しなければ不在)</summary>
    private static string? TypeOf(JsonElement node)
    {
        if (
            !node.TryGetProperty("location.type", out var type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() is not { Length: > 0 } name
        )
        {
            return null;
        }

        return
            node.TryGetProperty("location.namespace", out var space)
            && space.ValueKind == JsonValueKind.String
            && space.GetString() is { Length: > 0 } prefix
            ? $"{prefix}.{name}"
            : name;
    }

    /// <summary>
    /// node の trait の key と value の組
    /// 実行体が `traits` を報告する形式は key 一つの object の配列
    /// value のない trait の value は空文字列
    /// </summary>
    private static KeyValuePair<string, string>[] TraitsOf(JsonElement node)
    {
        if (
            !node.TryGetProperty("traits", out var traits)
            || traits.ValueKind != JsonValueKind.Array
        )
        {
            return [];
        }

        return traits
            .EnumerateArray()
            .Where(trait => trait.ValueKind == JsonValueKind.Object)
            .SelectMany(trait => trait.EnumerateObject())
            .Select(pair =>
                KeyValuePair.Create(
                    pair.Name,
                    pair.Value.ValueKind == JsonValueKind.String
                        ? pair.Value.GetString() ?? ""
                        : pair.Value.GetRawText()
                )
            )
            .ToArray();
    }

    /// <summary>node の test method の名前(引数の型の並びは除外)(実行体が位置を報告しなければ不在)</summary>
    private static string? MethodOf(JsonElement node)
    {
        if (
            !node.TryGetProperty("location.method", out var method)
            || method.ValueKind != JsonValueKind.String
            || method.GetString() is not { Length: > 0 } name
        )
        {
            return null;
        }

        var open = name.IndexOf('(', StringComparison.Ordinal);
        return open < 0 ? name : name[..open];
    }
}
