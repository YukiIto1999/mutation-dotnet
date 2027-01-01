using System.Text.Json;

namespace Mutation.Worker;

/// <summary>deps.json の targets が載せる一つの library の managed assembly の単純名</summary>
/// <param name="IsProject">package や単独の file ではなく同じ solution の project かどうかを示す値</param>
/// <param name="Assemblies">
/// assembly の単純名の列
/// RID ごとの資産を含み重複があり得る列
/// </param>
internal sealed record DeclaredLibrary(bool IsProject, IReadOnlyList<string> Assemblies);

/// <summary>テストの deps.json が宣言する依存</summary>
internal static class DependencyManifest
{
    /// <summary>テスト assembly の隣の deps.json の path</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <returns>deps.json の path(file が無い可能性)</returns>
    internal static string PathFor(string testAssembly) =>
        Path.ChangeExtension(testAssembly, ".deps.json");

    /// <summary>deps.json が載せる library の全体</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <returns>テスト自身を含む library の列(deps.json が無ければ不在)</returns>
    internal static IReadOnlyList<DeclaredLibrary>? Read(string testAssembly)
    {
        var path = PathFor(testAssembly);
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        var projects = document.RootElement.TryGetProperty("libraries", out var libraries)
            ? libraries
                .EnumerateObject()
                .Where(library =>
                    library.Value.TryGetProperty("type", out var type)
                    && type.ValueEquals("project")
                )
                .Select(library => library.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        return document
            .RootElement.GetProperty("targets")
            .EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject())
            .Select(library => new DeclaredLibrary(
                projects.Contains(library.Name),
                Assemblies(library.Value)
            ))
            .ToArray();
    }

    /// <summary>一つの library の managed assembly の単純名</summary>
    private static string[] Assemblies(JsonElement library)
    {
        var portable = library.TryGetProperty("runtime", out var runtime)
            ? runtime.EnumerateObject().Select(asset => asset.Name)
            : [];
        var specific = library.TryGetProperty("runtimeTargets", out var targets)
            ? targets
                .EnumerateObject()
                .Where(asset =>
                    asset.Value.TryGetProperty("assetType", out var type)
                    && type.ValueEquals("runtime")
                )
                .Select(asset => asset.Name)
            : [];
        return
        [
            .. portable.Concat(specific).Select(name => Path.GetFileNameWithoutExtension(name)),
        ];
    }
}
