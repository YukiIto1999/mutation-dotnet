using System.Text.Json;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>MSBuild の評価一回が返した property と一種類の item</summary>
/// <param name="root">`dotnet msbuild -getProperty -getItem` が書いた JSON の全体</param>
/// <param name="itemType">問い合わせた item の種類</param>
internal sealed class ProjectEvaluation(JsonElement root, string itemType)
{
    /// <summary>
    /// 評価した target framework
    /// 外側の評価でも target framework を持たない project でも空
    /// </summary>
    public string TargetFramework => Property("TargetFramework");

    /// <summary>
    /// 外側の評価ならその下に並ぶ target framework
    /// 並びが一つでも外側の評価では条件付きの property と item は未決定
    /// </summary>
    public IReadOnlyList<string> Inner =>
        TargetFramework.Length > 0
            ? []
            :
            [
                .. Property("TargetFrameworks")
                    .Split(
                        ';',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                    )
                    .Distinct(StringComparer.OrdinalIgnoreCase),
            ];

    /// <summary>問い合わせた item の列</summary>
    public IEnumerable<ProjectItem> Items =>
        root.GetProperty(nameof(Items))
            .GetProperty(itemType)
            .EnumerateArray()
            .Select(item => new ProjectItem(item));

    /// <summary>property が大文字小文字を問わず true か</summary>
    /// <param name="name">問い合わせた property の名前</param>
    /// <returns>true なら真</returns>
    public bool IsTrue(string name) =>
        string.Equals(Property(name), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// テストの対象になる assembly を持つ project への参照の絶対 path
    /// `ReferenceOutputAssembly` が false の参照は数える対象から除外
    /// </summary>
    /// <remarks>`ProjectReference` を問い合わせた評価でだけ使用</remarks>
    public IEnumerable<string> ReferencedProjects =>
        Items
            .Where(item => !item.IsFalse("ReferenceOutputAssembly"))
            .Select(item => item.FullPath)
            .Distinct(StringComparer.Ordinal);

    /// <summary>property の値</summary>
    private string Property(string name) =>
        root.GetProperty("Properties").GetProperty(name).GetString() ?? "";
}

/// <summary>評価が返した item 一件</summary>
/// <param name="metadata">item の metadata の JSON</param>
internal readonly struct ProjectItem(JsonElement metadata)
{
    /// <summary>item が指す file の絶対 path</summary>
    public string FullPath => Path.GetFullPath(metadata.GetProperty(nameof(FullPath)).GetString()!);

    /// <summary>metadata が大文字小文字を問わず false と書かれているか</summary>
    /// <param name="name">metadata の名前</param>
    /// <returns>false と書かれていれば真(書かれていなければ偽)</returns>
    public bool IsFalse(string name) =>
        metadata.TryGetProperty(name, out var value)
        && string.Equals(value.GetString(), "false", StringComparison.OrdinalIgnoreCase);
}
