using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace Mutation.Worker;

/// <summary>.NET host がテスト実行体の起動時に決める AppContext の値の、worker の中での再現</summary>
/// <remarks>
/// worker は自分の deps.json で起動するので、host が決めた値は worker の配置を指す。テストが読むのはテストの配置を指す値である
/// CLR の束縛は起動時の値で決まり、ここでの書き換えの影響を受けない
/// </remarks>
internal static class TestHostProperties
{
    /// <summary>worker の配置を指す値の、テストの配置を指す値への置き換え</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="dependencies">テストの deps.json の解決</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="targetPath">この process が読み込む差し替え対象 assembly の絶対 path</param>
    public static void Adopt(string testAssembly, AssemblyDependencyResolver dependencies, string targetAssemblyName, string targetPath)
    {
        var testDirectory = Path.GetDirectoryName(testAssembly) ?? ".";
        var worker = Path.GetDirectoryName(typeof(TestHostProperties).Assembly.Location) ?? ".";
        var depsFile = Path.ChangeExtension(testAssembly, ".deps.json");
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", testDirectory + Path.DirectorySeparatorChar);
        AppContext.SetData("TRUSTED_PLATFORM_ASSEMBLIES",
            string.Join(Path.PathSeparator, TrustedAssemblies(worker, testDirectory, depsFile, dependencies, targetAssemblyName, targetPath)));
        if (File.Exists(depsFile))
        {
            AppContext.SetData("APP_CONTEXT_DEPS_FILES",
                string.Join(';', Entries("APP_CONTEXT_DEPS_FILES", ';').Where(path => !IsIn(path, worker)).Prepend(depsFile)));
        }
    }

    /// <summary>この process が使う共有 framework の assembly と、テストの依存の assembly の path の列</summary>
    /// <remarks>共有 framework とテストの依存が同じ名前を持てば、この process が読み込む共有 framework の側だけを残す</remarks>
    private static IEnumerable<string> TrustedAssemblies(string worker, string testDirectory, string depsFile,
        AssemblyDependencyResolver dependencies, string targetAssemblyName, string targetPath)
    {
        var shared = Entries("TRUSTED_PLATFORM_ASSEMBLIES", Path.PathSeparator).Where(path => !IsIn(path, worker)).ToArray();
        var names = shared.Select(path => Path.GetFileNameWithoutExtension(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // deps.json が無いテストでは、host はテストの directory の全 assembly をテストの依存とみなす
        var declared = File.Exists(depsFile)
            ? DeclaredAssemblies(depsFile)
            : Directory.EnumerateFiles(testDirectory, "*.dll").Select(path => Path.GetFileNameWithoutExtension(path));
        return shared.Concat(declared
            .Where(names.Add)
            .Select(name => string.Equals(name, targetAssemblyName, StringComparison.OrdinalIgnoreCase)
                ? targetPath
                : dependencies.ResolveAssemblyToPath(new AssemblyName(name)))
            .OfType<string>());
    }

    /// <summary>deps.json が載せる managed assembly の単純名の列 RID ごとの資産を含み、重複があり得る</summary>
    private static List<string> DeclaredAssemblies(string depsFile)
    {
        using var stream = File.OpenRead(depsFile);
        using var document = JsonDocument.Parse(stream);
        var names = new List<string>();
        var libraries = document.RootElement.GetProperty("targets").EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject())
            .Select(library => library.Value);
        foreach (var library in libraries)
        {
            if (library.TryGetProperty("runtime", out var portable))
            {
                names.AddRange(portable.EnumerateObject().Select(asset => Path.GetFileNameWithoutExtension(asset.Name)));
            }
            if (library.TryGetProperty("runtimeTargets", out var specific))
            {
                names.AddRange(specific.EnumerateObject()
                    .Where(asset => asset.Value.TryGetProperty("assetType", out var type) && type.ValueEquals("runtime"))
                    .Select(asset => Path.GetFileNameWithoutExtension(asset.Name)));
            }
        }
        return names;
    }

    /// <summary>host が決めた path の列の値</summary>
    private static string[] Entries(string property, char separator) =>
        (AppContext.GetData(property) as string ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>directory の直下の file か</summary>
    private static bool IsIn(string path, string directory) =>
        string.Equals(Path.GetDirectoryName(path), directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
