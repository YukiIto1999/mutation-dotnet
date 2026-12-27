using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Mutation.Worker;

/// <summary>配置した assembly のどこかにあれば全ての test class に及ぶ、テストをまたぐ hook と通知の受け手と基盤の object の有無</summary>
/// <remarks>
/// TUnit の hook と event receiver、MSTest の assembly の hook は、テスト assembly の参照する library に宣言しても走る。
/// TUnit と xUnit v3 の基盤は、class か session の全テストで共有する object を宣言なしに渡すので、それを得る呼び出しがあれば共有するとみなす。
/// 読み込みは process の状態を変えるので、assembly を読み込まずに metadata だけを読む
/// </remarks>
/// <param name="BeyondClasses">test class をまたいで一度だけ走るものか、test class をまたいで共有する object があるか</param>
/// <param name="EveryClass">どの test class でも、class に一度だけ走るものか class の全テストが共有する object があるか</param>
/// <param name="SharedData">テスト assembly の外の型が、TUnit の data source の object を共有しうるか</param>
public sealed record DeployedLifetimes(bool BeyondClasses, bool EveryClass, bool SharedData)
{
    /// <summary>fixture の instance を class の全テストで共有する基盤の file 名</summary>
    private const string SharedInstanceFramework = "nunit.framework.dll";

    /// <summary>TUnit の HookType.Class の値。より大きい値は assembly か test session か発見の範囲を指す</summary>
    private const int ClassHook = 1;

    /// <summary>TUnit の hook の属性。値は、どの test class にも及ぶ宣言か</summary>
    private static readonly Dictionary<string, bool> TUnitHooks = new(StringComparer.Ordinal)
    {
        ["BeforeAttribute"] = false,
        ["AfterAttribute"] = false,
        ["BeforeEveryAttribute"] = true,
        ["AfterEveryAttribute"] = true,
    };

    /// <summary>基盤が共有する object を得る呼び出し。値は、class の全テストで共有するものか。false は test class をまたぐ</summary>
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

    /// <summary>基盤自身の、共有する object を扱う assembly の file 名</summary>
    private static readonly string[] Frameworks = ["TUnit.Core.dll", "TUnit.Engine.dll"];

    /// <summary>テスト assembly と、その隣に配置した managed assembly の宣言の読み取り</summary>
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

    /// <summary>一つの file の宣言の有無。読めない file は、何でも共有するとみなす</summary>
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

    /// <summary>managed の metadata を持つ file か。PE でない file は持たない</summary>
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
        var receivers = Implemented(
            reader,
            References(
                reader,
                "TUnit.Core.Interfaces",
                name =>
                    name.StartsWith("IFirstTestIn", StringComparison.Ordinal)
                    || name.StartsWith("ILastTestIn", StringComparison.Ordinal)
            )
        );
        var assemblyHooks = Applied(
            reader,
            References(
                reader,
                "Microsoft.VisualStudio.TestTools.UnitTesting",
                name => name is "AssemblyInitializeAttribute" or "AssemblyCleanupAttribute"
            )
        );
        var hooks = Applied(reader, References(reader, "TUnit.Core", TUnitHooks.ContainsKey))
            .Select(hook =>
                (
                    EveryClass: TUnitHooks[hook.Name],
                    Range: FirstArgument(reader.GetBlobReader(hook.Value))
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
            References(
                reader,
                "TUnit.Core",
                name => name.StartsWith("ClassDataSourceAttribute", StringComparison.Ordinal)
            ).Count > 0
        );
    }

    /// <summary>assembly の呼び出す、基盤が共有する object を得る member。値は、class の全テストで共有するものか</summary>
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

    /// <summary>assembly の参照する、名前空間の型の名前</summary>
    private static Dictionary<EntityHandle, string> References(
        MetadataReader reader,
        string space,
        Func<string, bool> selected
    ) =>
        reader
            .TypeReferences.Select(handle =>
                (Handle: (EntityHandle)handle, Type: reader.GetTypeReference(handle))
            )
            .Where(reference => reader.StringComparer.Equals(reference.Type.Namespace, space))
            .Select(reference => (reference.Handle, Name: reader.GetString(reference.Type.Name)))
            .Where(reference => selected(reference.Name))
            .ToDictionary(reference => reference.Handle, reference => reference.Name);

    /// <summary>assembly が付けた、指定した型の属性の名前と値</summary>
    private static List<(string Name, BlobHandle Value)> Applied(
        MetadataReader reader,
        Dictionary<EntityHandle, string> attributes
    )
    {
        var applied = new List<(string, BlobHandle)>();
        if (attributes.Count == 0)
        {
            return applied;
        }

        foreach (var handle in reader.CustomAttributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (
                attribute.Constructor.Kind == HandleKind.MemberReference
                && attributes.TryGetValue(
                    reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
                    out var name
                )
            )
            {
                applied.Add((name, attribute.Value));
            }
        }

        return applied;
    }

    /// <summary>構築子の先頭の引数の enum の値。先頭の 2 byte は属性の値の版を表す</summary>
    private static int FirstArgument(BlobReader value)
    {
        value.ReadUInt16();
        return value.ReadInt32();
    }

    /// <summary>assembly の型が実装する、指定した interface の名前</summary>
    private static List<string> Implemented(
        MetadataReader reader,
        Dictionary<EntityHandle, string> interfaces
    )
    {
        if (interfaces.Count == 0)
        {
            return [];
        }

        return
        [
            .. reader
                .TypeDefinitions.SelectMany(type =>
                    reader.GetTypeDefinition(type).GetInterfaceImplementations()
                )
                .Select(implementation =>
                    interfaces.GetValueOrDefault(
                        reader.GetInterfaceImplementation(implementation).Interface
                    )
                )
                .OfType<string>(),
        ];
    }
}
