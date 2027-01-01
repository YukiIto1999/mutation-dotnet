using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Mutation.Worker;

/// <summary>テストをまたぐ hook と通知の受け手と基盤の object のうち配置した assembly のどこかにあれば全ての test class に及ぶものの有無</summary>
/// <remarks>
/// TUnit の hook と event receiver と MSTest の assembly の hook はテスト assembly が参照する library に宣言しても走るもの
/// TUnit と xUnit v3 の基盤は class か session の全テストで共有する object を宣言なしに渡すのでそれを得る呼び出しがあれば共有するとみなす判定
/// 読み込みは process の状態を変えるので assembly を読み込まずに読むのは metadata だけ
/// </remarks>
/// <param name="BeyondClasses">test class をまたいで一度だけ走るものか test class をまたいで共有する object の有無</param>
/// <param name="EveryClass">どの test class でも class に一度だけ走るものか class の全テストが共有する object の有無</param>
/// <param name="SharedData">テスト assembly の外の型が TUnit の data source の object を共有する可能性の有無</param>
public sealed record DeployedLifetimes(bool BeyondClasses, bool EveryClass, bool SharedData)
{
    /// <summary>fixture の instance を class の全テストで共有する基盤の file 名</summary>
    private const string SharedInstanceFramework = "nunit.framework.dll";

    /// <summary>
    /// TUnit の HookType.Class の値
    /// より大きい値が指す範囲は assembly か test session か発見
    /// </summary>
    private const int ClassHook = 1;

    /// <summary>
    /// TUnit の hook の属性
    /// 値はどの test class にも及ぶ宣言かどうか
    /// </summary>
    private static readonly Dictionary<string, bool> TUnitHooks = new(StringComparer.Ordinal)
    {
        ["BeforeAttribute"] = false,
        ["AfterAttribute"] = false,
        ["BeforeEveryAttribute"] = true,
        ["AfterEveryAttribute"] = true,
    };

    /// <summary>
    /// 基盤が共有する object を得る呼び出し
    /// 値は class の全テストで共有するものかどうか(false は test class をまたぐもの)
    /// </summary>
    private static readonly Dictionary<(string Type, string Member), bool> SharedObjects = new()
    {
        [("TUnit.Core.TestContext", "get_ClassContext")] = true,
        [("TUnit.Core.ClassHookContext", "get_Current")] = true,
        [("TUnit.Core.ClassHookContext", "get_AssemblyContext")] = false,
        [("TUnit.Core.AssemblyHookContext", "get_Current")] = false,
        [("TUnit.Core.TestSessionContext", "get_Current")] = false,
        [("TUnit.Core.TestDiscoveryContext", "get_Current")] = false,
        [("TUnit.Core.BeforeTestDiscoveryContext", "get_Current")] = false,
        [("TUnit.Core.Interfaces.ITestDependencies", "GetTests")] = false,
        [("Xunit.ITestContext", "get_KeyValueStorage")] = false,
    };

    /// <summary>基盤自身の assembly のうち共有する object を扱うものの file 名</summary>
    private static readonly string[] Frameworks = ["TUnit.Core.dll", "TUnit.Engine.dll"];

    /// <summary>テスト assembly とその隣に配置した managed assembly の宣言の読み取り</summary>
    /// <param name="testAssembly">テスト assembly の path</param>
    /// <returns>全ての assembly の宣言を合わせた有無</returns>
    public static DeployedLifetimes Read(string testAssembly)
    {
        var directory = Path.GetDirectoryName(testAssembly)!;
        var name = Path.GetFileName(testAssembly);
        var found = new DeployedLifetimes(
            false,
            File.Exists(Path.Combine(directory, SharedInstanceFramework)),
            false
        );
        foreach (
            var path in Directory
                .EnumerateFiles(directory, "*.dll")
                .Where(path =>
                    !Frameworks.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                )
        )
        {
            var one = ReadFile(path);
            found = new DeployedLifetimes(
                found.BeyondClasses || one.BeyondClasses,
                found.EveryClass || one.EveryClass,
                found.SharedData
                    || one.SharedData
                        && !string.Equals(
                            Path.GetFileName(path),
                            name,
                            StringComparison.OrdinalIgnoreCase
                        )
            );
        }

        return found;
    }

    /// <summary>
    /// 一つの file の宣言の有無
    /// 読めない file は何でも共有するとみなす扱い
    /// </summary>
    private static DeployedLifetimes ReadFile(string path)
    {
        try
        {
            using var image = new PEReader(File.OpenRead(path));
            return Managed(image)
                ? Read(image.GetMetadataReader())
                : new DeployedLifetimes(false, false, false);
        }
        catch (Exception exception)
            when (exception is BadImageFormatException or IOException or UnauthorizedAccessException
            )
        {
            return new DeployedLifetimes(true, true, true);
        }
    }

    /// <summary>managed の metadata を持つ file かどうかの判定(PE でない file は非該当)</summary>
    private static bool Managed(PEReader image)
    {
        try
        {
            return image.HasMetadata;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    /// <summary>一つの assembly の宣言の有無</summary>
    private static DeployedLifetimes Read(MetadataReader reader)
    {
        var receivers = MetadataDeclarations.Implemented(
            reader,
            MetadataDeclarations.References(
                reader,
                "TUnit.Core.Interfaces",
                name =>
                    name.StartsWith("IFirstTestIn", StringComparison.Ordinal)
                    || name.StartsWith("ILastTestIn", StringComparison.Ordinal)
            )
        );
        var assemblyHooks = MetadataDeclarations.Applied(
            reader,
            MetadataDeclarations.References(
                reader,
                "Microsoft.VisualStudio.TestTools.UnitTesting",
                name => name is "AssemblyInitializeAttribute" or "AssemblyCleanupAttribute"
            )
        );
        var hooks = MetadataDeclarations
            .Applied(
                reader,
                MetadataDeclarations.References(reader, "TUnit.Core", TUnitHooks.ContainsKey)
            )
            .Select(hook =>
                (
                    EveryClass: TUnitHooks[hook.Name],
                    Range: MetadataDeclarations.FirstArgument(reader.GetBlobReader(hook.Value))
                )
            )
            .ToArray();
        var objects = Obtained(reader);
        return new DeployedLifetimes(
            objects.Contains(false)
                || assemblyHooks.Count > 0
                || Array.Exists(hooks, hook => hook.Range > ClassHook)
                || receivers.Exists(name => !PerClass(name)),
            objects.Contains(true)
                || Array.Exists(hooks, hook => hook.EveryClass && hook.Range == ClassHook)
                || receivers.Exists(PerClass),
            MetadataDeclarations
                .References(
                    reader,
                    "TUnit.Core",
                    name => name.StartsWith("ClassDataSourceAttribute", StringComparison.Ordinal)
                )
                .Count > 0
        );
    }

    /// <summary>
    /// 基盤が共有する object を得るために assembly が呼び出す member
    /// 値は class の全テストで共有するものかどうか
    /// </summary>
    private static HashSet<bool> Obtained(MetadataReader reader)
    {
        var obtained = new HashSet<bool>();
        foreach (
            var member in reader
                .MemberReferences.Select(reader.GetMemberReference)
                .Where(member => member.Parent.Kind == HandleKind.TypeReference)
        )
        {
            var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
            if (
                SharedObjects.TryGetValue(
                    (
                        $"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}",
                        reader.GetString(member.Name)
                    ),
                    out var perClass
                )
            )
            {
                obtained.Add(perClass);
            }
        }

        return obtained;
    }

    /// <summary>test class ごとの通知の受け手の interface か</summary>
    private static bool PerClass(string receiver) =>
        receiver.Contains("InClass", StringComparison.Ordinal);
}
