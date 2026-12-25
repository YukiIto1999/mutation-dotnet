using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Mutation.Worker;

/// <summary>配置した assembly のどこかに宣言すれば全ての test class に及ぶ、hook と通知の受け手の有無</summary>
/// <remarks>
/// TUnit の hook と event receiver、MSTest の assembly の hook は、テスト assembly の参照する library に宣言しても走る。
/// 読み込みは process の状態を変えるので、assembly を読み込まずに metadata だけを読む
/// </remarks>
/// <param name="BeyondClasses">test class をまたいで一度だけ走るものがあるか</param>
/// <param name="EveryClass">どの test class でも、class に一度だけ走るものか class の全テストが共有する instance があるか</param>
public sealed record DeployedLifetimes(bool BeyondClasses, bool EveryClass)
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

    /// <summary>directory の直下の managed assembly の宣言の読み取り</summary>
    /// <param name="directory">テスト assembly の directory</param>
    /// <returns>全ての assembly の宣言を合わせた有無</returns>
    public static DeployedLifetimes Read(string directory)
    {
        var beyond = false;
        var every = File.Exists(Path.Combine(directory, SharedInstanceFramework));
        foreach (var path in Directory.EnumerateFiles(directory, "*.dll"))
        {
            using var image = new PEReader(File.OpenRead(path));
            if (Managed(image))
            {
                var found = Read(image.GetMetadataReader());
                beyond |= found.BeyondClasses;
                every |= found.EveryClass;
            }
        }

        return new DeployedLifetimes(beyond, every);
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
        var receivers = Implemented(reader, References(reader, "TUnit.Core.Interfaces",
            name => name.StartsWith("IFirstTestIn", StringComparison.Ordinal) || name.StartsWith("ILastTestIn", StringComparison.Ordinal)));
        var assemblyHooks = Applied(reader, References(reader, "Microsoft.VisualStudio.TestTools.UnitTesting", name => name is "AssemblyInitializeAttribute" or "AssemblyCleanupAttribute"));
        var hooks = Applied(reader, References(reader, "TUnit.Core", TUnitHooks.ContainsKey))
            .Select(hook => (EveryClass: TUnitHooks[hook.Name], Range: FirstArgument(reader.GetBlobReader(hook.Value)))).ToArray();
        return new DeployedLifetimes(
            assemblyHooks.Count > 0 || Array.Exists(hooks, hook => hook.Range > ClassHook) || receivers.Exists(name => !PerClass(name)),
            Array.Exists(hooks, hook => hook.EveryClass && hook.Range == ClassHook) || receivers.Exists(PerClass));
    }

    /// <summary>test class ごとの通知の受け手の interface か</summary>
    private static bool PerClass(string receiver) => receiver.Contains("InClass", StringComparison.Ordinal);

    /// <summary>assembly の参照する、名前空間の型の名前</summary>
    private static Dictionary<EntityHandle, string> References(MetadataReader reader, string space, Func<string, bool> selected) =>
        reader.TypeReferences
            .Select(handle => (Handle: (EntityHandle)handle, Type: reader.GetTypeReference(handle)))
            .Where(reference => reader.StringComparer.Equals(reference.Type.Namespace, space))
            .Select(reference => (reference.Handle, Name: reader.GetString(reference.Type.Name)))
            .Where(reference => selected(reference.Name))
            .ToDictionary(reference => reference.Handle, reference => reference.Name);

    /// <summary>assembly が付けた、指定した型の属性の名前と値</summary>
    private static List<(string Name, BlobHandle Value)> Applied(MetadataReader reader, Dictionary<EntityHandle, string> attributes)
    {
        var applied = new List<(string, BlobHandle)>();
        if (attributes.Count == 0)
        {
            return applied;
        }

        foreach (var handle in reader.CustomAttributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind == HandleKind.MemberReference
                && attributes.TryGetValue(reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent, out var name))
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
    private static List<string> Implemented(MetadataReader reader, Dictionary<EntityHandle, string> interfaces)
    {
        if (interfaces.Count == 0)
        {
            return [];
        }

        return [.. reader.TypeDefinitions
            .SelectMany(type => reader.GetTypeDefinition(type).GetInterfaceImplementations())
            .Select(implementation => interfaces.GetValueOrDefault(reader.GetInterfaceImplementation(implementation).Interface))
            .OfType<string>()];
    }
}
