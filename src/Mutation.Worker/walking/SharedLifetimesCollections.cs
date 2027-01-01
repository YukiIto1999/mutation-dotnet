using System.Reflection;

namespace Mutation.Worker;

public sealed partial class SharedLifetimes
{
    /// <summary>xUnit の collection の定義の属性の完全名</summary>
    internal const string CollectionDefinition = "Xunit.CollectionDefinitionAttribute";

    /// <summary>test class の collection を宣言する xUnit v3 の属性の interface の完全名</summary>
    private const string XunitCollection = "Xunit.v3.ICollectionAttribute";

    /// <summary>xUnit の collection の定義の class</summary>
    /// <remarks>xUnit v3 の collection の属性が型で指す class は<c>CollectionDefinition</c> が無くてもほかの assembly にあっても定義</remarks>
    /// <param name="types">テスト assembly の型</param>
    /// <returns>定義の属性を持つ class と collection の属性が指す class</returns>
    internal static IReadOnlyList<Type> Definitions(IReadOnlyCollection<Type> types) =>
        [
            .. types
                .Where(type =>
                    WalkOrder
                        .Attributes(type)
                        .Any(attribute => WalkOrder.Is(attribute, CollectionDefinition))
                )
                .Union(
                    types
                        .SelectMany(type => type.CustomAttributes)
                        .Where(attribute =>
                            TypeDeclarations.Implements(attribute.AttributeType, XunitCollection)
                        )
                        .SelectMany(Pointed)
                ),
        ];

    /// <summary>test class に宣言した xUnit v3 の collection</summary>
    /// <param name="type">テストの class</param>
    /// <returns>collection の名前(宣言が無ければ test class だけの collection となり名前は不在)</returns>
    public string? Collection(Type type)
    {
        if (
            TypeDeclarations
                .Chain(type)
                .SelectMany(declaring => declaring.CustomAttributes)
                .FirstOrDefault(attribute =>
                    TypeDeclarations.Implements(attribute.AttributeType, XunitCollection)
                )
            is not { } collection
        )
        {
            return null;
        }

        var names = Pointed(collection)
            .Select(definition => $"{definition}")
            .Concat(
                collection.ConstructorArguments.Select(argument => argument.Value).OfType<string>()
            );
        return customCollections ? "collection *" : $"collection {string.Join(' ', names)}";
    }

    /// <summary>
    /// xUnit v3 が用意した属性かの判定
    /// collection の名前を決めるのは構築子か型の引数の型か文字列
    /// </summary>
    private static bool Standard(CustomAttributeData collection) =>
        collection.AttributeType.Namespace == "Xunit";

    /// <summary>collection の属性が構築子か型の引数で指す定義の class</summary>
    private static IEnumerable<Type> Pointed(CustomAttributeData collection) =>
        collection
            .AttributeType.GetGenericArguments()
            .Concat(
                collection.ConstructorArguments.Select(argument => argument.Value).OfType<Type>()
            );
}
