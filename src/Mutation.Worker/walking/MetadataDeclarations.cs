using System.Reflection.Metadata;

namespace Mutation.Worker;

/// <summary>
/// 参照する型と付けた属性と実装した interface の取得
/// assembly を読み込まずに metadata から取得
/// </summary>
internal static class MetadataDeclarations
{
    /// <summary>名前空間に属する型のうち assembly が参照する型の名前</summary>
    /// <param name="reader">assembly の metadata</param>
    /// <param name="space">型の名前空間</param>
    /// <param name="selected">型の名前を選ぶ条件</param>
    /// <returns>型の参照からその名前への対応</returns>
    internal static Dictionary<EntityHandle, string> References(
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

    /// <summary>assembly が付けた属性のうち指定した型の属性の名前と値</summary>
    /// <param name="reader">assembly の metadata</param>
    /// <param name="attributes">属性の型の参照からその名前への対応</param>
    /// <returns>付けた順の属性の名前と値</returns>
    internal static List<(string Name, BlobHandle Value)> Applied(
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

    /// <summary>
    /// 構築子の先頭の引数となる enum の値
    /// 先頭の 2 byte が表すのは属性の値の版
    /// </summary>
    /// <param name="value">属性の値</param>
    /// <returns>先頭の引数の値</returns>
    internal static int FirstArgument(BlobReader value)
    {
        value.ReadUInt16();
        return value.ReadInt32();
    }

    /// <summary>assembly の型が実装する指定した interface の名前</summary>
    /// <param name="reader">assembly の metadata</param>
    /// <param name="interfaces">interface の参照からその名前への対応</param>
    /// <returns>実装の数だけの interface の名前</returns>
    internal static List<string> Implemented(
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
