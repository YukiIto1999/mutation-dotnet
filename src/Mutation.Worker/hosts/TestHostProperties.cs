using System.Reflection;
using System.Runtime.Loader;

namespace Mutation.Worker;

/// <summary>.NET host がテスト実行体の起動時に決める AppContext の値を worker の中で再現するクラス</summary>
/// <remarks>
/// worker は自分の deps.json で起動するので host が決めた値が指すのは worker の配置
/// テストが読むのはテストの配置を指す値
/// CLR の束縛は起動時の値で決まりここでの書き換えによる影響はなし
/// </remarks>
internal static class TestHostProperties
{
    /// <summary>worker の配置を指す値からテストの配置を指す値への置き換え</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="dependencies">テストの deps.json の解決</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="targetPath">この process が読み込む差し替え対象 assembly の絶対 path</param>
    public static void Adopt(
        string testAssembly,
        AssemblyDependencyResolver dependencies,
        string targetAssemblyName,
        string targetPath
    )
    {
        var testDirectory = Path.GetDirectoryName(testAssembly)!;
        var worker = Path.GetDirectoryName(typeof(TestHostProperties).Assembly.Location)!;
        var declared = DependencyManifest.Read(testAssembly);
        AppContext.SetData(
            "APP_CONTEXT_BASE_DIRECTORY",
            testDirectory + Path.DirectorySeparatorChar
        );
        AppContext.SetData(
            "TRUSTED_PLATFORM_ASSEMBLIES",
            string.Join(
                Path.PathSeparator,
                TrustedAssemblies(
                    worker,
                    testDirectory,
                    declared,
                    dependencies,
                    targetAssemblyName,
                    targetPath
                )
            )
        );
        if (declared is not null)
        {
            AppContext.SetData(
                "APP_CONTEXT_DEPS_FILES",
                string.Join(
                    ';',
                    Entries("APP_CONTEXT_DEPS_FILES", ';')
                        .Where(path => !IsIn(path, worker))
                        .Prepend(DependencyManifest.PathFor(testAssembly))
                )
            );
        }
    }

    /// <summary>この process が使う共有 framework の assembly とテストが依存する assembly の path の列</summary>
    /// <remarks>共有 framework とテストの依存が同じ名前を持つ場合に残すのはこの process が読み込む共有 framework の側だけ</remarks>
    private static IEnumerable<string> TrustedAssemblies(
        string worker,
        string testDirectory,
        IReadOnlyList<DeclaredLibrary>? libraries,
        AssemblyDependencyResolver dependencies,
        string targetAssemblyName,
        string targetPath
    )
    {
        var shared = Entries("TRUSTED_PLATFORM_ASSEMBLIES", Path.PathSeparator)
            .Where(path => !IsIn(path, worker))
            .ToArray();
        var names = shared
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // deps.json が無いテストで host がテストの依存とみなすのはテストの directory の全 assembly
        var declared =
            libraries?.SelectMany(library => library.Assemblies)
            ?? Directory
                .EnumerateFiles(testDirectory, "*.dll")
                .Select(path => Path.GetFileNameWithoutExtension(path));
        return shared.Concat(
            declared
                .Where(names.Add)
                .Select(name =>
                    string.Equals(name, targetAssemblyName, StringComparison.OrdinalIgnoreCase)
                        ? targetPath
                        : dependencies.ResolveAssemblyToPath(new AssemblyName(name))
                )
                .OfType<string>()
        );
    }

    /// <summary>host が決めた path の列の値</summary>
    private static string[] Entries(string property, char separator) =>
        (AppContext.GetData(property) as string ?? "").Split(
            separator,
            StringSplitOptions.RemoveEmptyEntries
        );

    /// <summary>directory の直下の file か</summary>
    private static bool IsIn(string path, string directory) =>
        string.Equals(
            Path.GetDirectoryName(path),
            directory,
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal
        );
}
