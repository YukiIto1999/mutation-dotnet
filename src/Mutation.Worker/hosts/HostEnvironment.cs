using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>テスト assembly を自 process へ読み込むための環境の整備</summary>
public static class HostEnvironment
{
    /// <summary>CLI がテストの deps を指定し対象 DLL を配備先にマウントして起動した worker かどうかを示す値</summary>
    internal static bool RunsInTestDeployment { get; } =
        Array.IndexOf(Environment.GetCommandLineArgs(), "--test-deployment") >= 0;

    /// <summary>assembly 解決の差し替えと基準 directory の付け替えを伴う変異 assembly の読み込み</summary>
    /// <remarks>
    /// worker は自分の deps.json で起動するのでテストの依存を引く元はテストの deps.json
    /// runtimes/&lt;rid&gt; の managed と native の資産を含めて選ぶのはテスト本来の実行と同じ file
    /// テストの directory の直下から探すのは deps.json が載せない assembly だけ
    /// 配備先にマウントした worker は初めからテストの deps.json で起動しており host が決めた値はそのまま
    /// </remarks>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="mutatedDirectory">変異 assembly の置き場</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <returns>読み込んだ変異 assembly</returns>
    public static Assembly Prepare(
        string testAssembly,
        string mutatedDirectory,
        string targetAssemblyName
    )
    {
        var testDirectory = Path.GetDirectoryName(testAssembly)!;
        var mutatedPath = Path.Combine(mutatedDirectory, targetAssemblyName + ".dll");
        var dependencies = new AssemblyDependencyResolver(testAssembly);
        if (RunsInTestDeployment)
        {
            AppContext.SetData(
                "APP_CONTEXT_BASE_DIRECTORY",
                testDirectory + Path.DirectorySeparatorChar
            );
        }
        else
        {
            TestHostProperties.Adopt(testAssembly, dependencies, targetAssemblyName, mutatedPath);
        }
        Environment.CurrentDirectory = testDirectory;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (string.Equals(name.Name, targetAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return context.LoadFromAssemblyPath(mutatedPath);
            }

            if (dependencies.ResolveAssemblyToPath(name) is { } declared)
            {
                return context.LoadFromAssemblyPath(declared);
            }
            var candidate = Path.Combine(testDirectory, name.Name + ".dll");
            return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
        };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
            dependencies.ResolveUnmanagedDllToPath(name) is { } native
                ? NativeLibrary.Load(native)
                : IntPtr.Zero;
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(mutatedPath);
    }

    /// <summary>専用 worker の managed entry assembly を本来の MTP テスト実行体に合わせる処理</summary>
    /// <param name="testAssembly">実行するテスト DLL の絶対 path</param>
    /// <returns>発見と検査に使う同じテスト実行体の入口</returns>
    internal static MethodInfo OpenPlatformEntry(string testAssembly)
    {
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(testAssembly);
        var entry =
            assembly.EntryPoint
            ?? throw new InvalidOperationException($"{testAssembly} に entry point がない");
        if (
            typeof(Assembly).GetMethod(
                "SetEntryAssembly",
                BindingFlags.Public | BindingFlags.Static,
                [typeof(Assembly)]
            )
            is not { } setEntry
        )
        {
            throw new PlatformNotSupportedException(
                "MTP worker execution requires a runtime with Assembly.SetEntryAssembly; the tool runtime cannot substitute for the test runtime"
            );
        }
        setEntry.Invoke(null, [assembly]);
        return entry;
    }

    /// <summary>読み込んだ assembly の path と MVID</summary>
    /// <remarks>
    /// 実際に default の読込文脈へ載った差し替え対象の assembly を名前で探す処理
    /// 複数の版が載っている場合は取り違えを避けるために処理を失敗させる仕様
    /// </remarks>
    /// <param name="simpleName">assembly の単純名</param>
    /// <returns>読み込んだ assembly の素性</returns>
    public static AssemblyIdentity Loaded(string simpleName)
    {
        var loaded = AssemblyLoadContext
            .Default.Assemblies.Where(a =>
                string.Equals(a.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
        return loaded.Length == 1
            ? new AssemblyIdentity(loaded[0].Location, loaded[0].ManifestModule.ModuleVersionId)
            : throw new InvalidOperationException(
                $"{simpleName} の読み込みが {loaded.Length} 件あり、使った assembly を一つに定められない"
            );
    }

    /// <summary>
    /// assembly の file の path と MVID
    /// 読み込まずに metadata から読む値
    /// </summary>
    /// <param name="assemblyPath">assembly の絶対 path</param>
    /// <returns>file の素性</returns>
    public static AssemblyIdentity OfFile(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var reader = new System.Reflection.PortableExecutable.PEReader(stream);
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(reader);
        return new AssemblyIdentity(
            Path.GetFullPath(assemblyPath),
            metadata.GetGuid(metadata.GetModuleDefinition().Mvid)
        );
    }

    /// <summary>テスト assembly の directory から使うテスト基盤の判別</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <returns>Microsoft.Testing.Platform の実行体なら真</returns>
    public static bool IsTestingPlatform(string testAssembly)
    {
        var testDirectory = Path.GetDirectoryName(testAssembly)!;
        // VSTest 用に build した MSTest も MTP の assembly を同梱するため実行体であること(entry point を持つこと)まで要求
        return File.Exists(Path.Combine(testDirectory, "Microsoft.Testing.Platform.dll"))
            && !File.Exists(Path.Combine(testDirectory, "xunit.core.dll"))
            && HasEntryPoint(testAssembly);
    }

    /// <summary>assembly が entry point を持つかの判定</summary>
    private static bool HasEntryPoint(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var reader = new System.Reflection.PortableExecutable.PEReader(stream);
        return reader.PEHeaders.CorHeader is { EntryPointTokenOrRelativeVirtualAddress: not 0 };
    }
}
