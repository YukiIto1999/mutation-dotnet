using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Mutation.Worker;

/// <summary>テストをまたいで状態を持ち越す fixture と hook の寿命</summary>
/// <remarks>
/// test class か collection の中で一度だけ作る fixture と hook は、それを共有するテストを一つの単位にまとめれば、単位ごとの実行でも寿命が揃う。
/// 単位を分けると、変異が fixture の object に残した状態で後のテストが失敗する検出を見逃す。
/// 単位の外で一度だけ作るものは単位ごとの実行で作り直されるので、共有するテストを証明に使わない
/// </remarks>
public sealed class SharedLifetimes
{
    /// <summary>xUnit の collection の定義の属性の完全名</summary>
    internal const string CollectionDefinition = "Xunit.CollectionDefinitionAttribute";

    /// <summary>namespace の全テストの前後に一度だけ走る NUnit の fixture の属性の完全名</summary>
    internal const string SetUpFixture = "NUnit.Framework.SetUpFixtureAttribute";

    /// <summary>test class に一度だけ走る MSTest の hook の属性の完全名</summary>
    private static readonly string[] MstestClassHooks =
    [
        "Microsoft.VisualStudio.TestTools.UnitTesting.ClassInitializeAttribute",
        "Microsoft.VisualStudio.TestTools.UnitTesting.ClassCleanupAttribute",
    ];

    /// <summary>TUnit の hook を宣言する属性の完全名</summary>
    private static readonly string[] TUnitHooks =
    [
        "TUnit.Core.BeforeAttribute",
        "TUnit.Core.AfterAttribute",
    ];

    /// <summary>ほかのテストの後に走らせ、その結果を読みうる TUnit の属性の完全名</summary>
    private const string TUnitDependsOn = "TUnit.Core.DependsOnAttribute";

    /// <summary>object をテストの間で共有しうる TUnit の data source の属性の完全名の先頭</summary>
    private const string TUnitClassDataSource = "TUnit.Core.ClassDataSourceAttribute";

    /// <summary>object を test class の全テストで共有する、TUnit の data source の共有の名前</summary>
    private const string PerClass = "PerClass";

    /// <summary>object を共有しない、TUnit の data source の共有の名前</summary>
    private const string Unshared = "None";

    /// <summary>テストの method を宣言する TUnit の属性の基底の完全名</summary>
    private const string TUnitTest = "TUnit.Core.BaseTestAttribute";

    /// <summary>テストの引数か property の値を作る TUnit の属性の interface の完全名</summary>
    private const string TUnitDataSource = "TUnit.Core.IDataSourceAttribute";

    /// <summary>定数だけを渡す TUnit の data source の属性の完全名の先頭</summary>
    private const string TUnitArguments = "TUnit.Core.ArgumentsAttribute";

    /// <summary>test class の全テストが共有する fixture を宣言する xUnit の interface の完全名</summary>
    private const string XunitClassFixture = "Xunit.IClassFixture`1";

    /// <summary>collection の全テストが共有する fixture を宣言する xUnit の interface の完全名</summary>
    private const string XunitCollectionFixture = "Xunit.ICollectionFixture`1";

    /// <summary>test class の collection を宣言する xUnit v3 の属性の interface の完全名</summary>
    private const string XunitCollection = "Xunit.v3.ICollectionAttribute";

    /// <summary>assembly の全テストが共有する fixture を宣言する xUnit v3 の属性の interface の完全名</summary>
    private const string XunitAssemblyFixture = "Xunit.v3.IAssemblyFixtureAttribute";

    /// <summary>型の宣言を調べる範囲</summary>
    [SuppressMessage(
        "Major Vulnerability",
        "S3011:Reflection should not be used to increase accessibility",
        Justification = "非公開の hook や data source の宣言の属性を読むだけで、member を呼ばない"
    )]
    private const BindingFlags Declared =
        BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.Static
        | BindingFlags.Instance
        | BindingFlags.DeclaredOnly;

    /// <summary>配置した assembly のどこかに宣言すれば全ての test class に及ぶもの</summary>
    private readonly DeployedLifetimes deployed;

    /// <summary>SetUpFixture のある名前空間</summary>
    private readonly string[] setUpSpaces;

    /// <summary>collection の全テストが共有する fixture を持つ collection の定義があるか</summary>
    private readonly bool collectionFixtures;

    /// <summary>collection の各 class の全テストが共有する fixture を持つ collection の定義があるか</summary>
    private readonly bool classFixtureDefinitions;

    /// <summary>collection の名前と定義を自ら決める独自の属性があるので、宣言した collection と fixture を見分けられないか</summary>
    private readonly bool customCollections;

    /// <summary>assembly の全テストが共有する fixture があるか</summary>
    private readonly bool assemblyFixtures;

    /// <summary>test class でない型が宣言した、TUnit の data source の object の共有の名前。data source が作る object に及ぶ</summary>
    private readonly HashSet<string> injected;

    /// <summary>テスト assembly の宣言の読み取り</summary>
    /// <param name="types">テスト assembly の型</param>
    /// <param name="assembly">テスト assembly の属性</param>
    /// <param name="deployed">配置した assembly の宣言</param>
    public SharedLifetimes(
        IReadOnlyCollection<Type> types,
        IEnumerable<CustomAttributeData> assembly,
        DeployedLifetimes deployed
    )
    {
        this.deployed = deployed;
        setUpSpaces =
        [
            .. types
                .Where(type =>
                    type.CustomAttributes.Any(attribute => WalkOrder.Is(attribute, SetUpFixture))
                )
                .Select(type => type.Namespace ?? "")
                .Distinct(StringComparer.Ordinal),
        ];
        assemblyFixtures = assembly.Any(attribute =>
            Implements(attribute.AttributeType, XunitAssemblyFixture)
        );
        customCollections = types
            .SelectMany(type => type.CustomAttributes)
            .Any(attribute =>
                Implements(attribute.AttributeType, XunitCollection) && !Standard(attribute)
            );
        var definitions = Definitions(types);
        collectionFixtures =
            customCollections
            || types.Concat(definitions).Any(type => Implements(type, XunitCollectionFixture));
        classFixtureDefinitions =
            customCollections || definitions.Any(type => Implements(type, XunitClassFixture));
        var suites = types
            .Where(type =>
                type.GetMethods()
                    .Any(method =>
                        method.CustomAttributes.Any(attribute => WalkOrder.Is(attribute, TUnitTest))
                    )
            )
            .SelectMany(Chain)
            .ToHashSet();
        injected =
        [
            .. types
                .Where(type => !suites.Contains(type))
                .SelectMany(type => Sharings(Declarations(type))),
        ];
        if (deployed.SharedData)
        {
            injected.Add(nameof(deployed.SharedData));
        }
    }

    /// <summary>xUnit の collection の定義の class</summary>
    /// <remarks>xUnit v3 の collection の属性が型で指す class は、<c>CollectionDefinition</c> が無くても、ほかの assembly にあっても、定義になる</remarks>
    /// <param name="types">テスト assembly の型</param>
    /// <returns>定義の属性を持つ class と、collection の属性が指す class</returns>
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
                        .Where(attribute => Implements(attribute.AttributeType, XunitCollection))
                        .SelectMany(Pointed)
                ),
        ];

    /// <summary>test class に宣言した xUnit v3 の collection</summary>
    /// <param name="type">テストの class</param>
    /// <returns>collection の名前。宣言が無ければ不在で、test class だけの collection になる</returns>
    public string? Collection(Type type)
    {
        if (
            Chain(type)
                .SelectMany(declaring => declaring.CustomAttributes)
                .FirstOrDefault(attribute => Implements(attribute.AttributeType, XunitCollection))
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

    /// <summary>fixture か hook を共有するので一つの単位にまとめる範囲</summary>
    /// <param name="type">テストの class。名前から引けなければ不在で、class の全テストが共有するとみなす</param>
    /// <param name="name">テストの class の名前</param>
    /// <returns>テストの属する範囲の名前。共有するものが無ければ空</returns>
    public IEnumerable<string> Scopes(Type? type, string name)
    {
        if (type is null)
        {
            yield return $"lifetime {name}";
            yield break;
        }

        var collection = Collection(type);
        if (
            deployed.EveryClass
            || Implements(type, XunitClassFixture)
            || classFixtureDefinitions && collection is not null
            || Sharings(type).Contains(PerClass, StringComparer.Ordinal)
            || Chain(type).SelectMany(declaring => declaring.GetMethods(Declared)).Any(ClassHook)
        )
        {
            yield return $"lifetime {name}";
        }

        if (collectionFixtures && collection is not null)
        {
            yield return collection;
        }
    }

    /// <summary>単位の外で一度だけ作る fixture か hook を、ほかの単位のテストと共有しうるか</summary>
    /// <param name="type">テストの class。名前から引けなければ不在で、class の宣言は調べない</param>
    /// <param name="name">テストの class の名前</param>
    /// <returns>共有しうるなら真</returns>
    public bool Outlive(Type? type, string name) =>
        deployed.BeyondClasses
        || assemblyFixtures
        || setUpSpaces.Any(space =>
            space.Length == 0 || name.StartsWith(space + ".", StringComparison.Ordinal)
        )
        || type is not null
            && (
                Chain(type)
                    .SelectMany(Declarations)
                    .Any(attribute => WalkOrder.Is(attribute, TUnitDependsOn))
                || Sharings(type).Any(sharing => sharing is not (Unshared or PerClass))
            );

    /// <summary>test class に一度だけ走る hook か</summary>
    private static bool ClassHook(MethodInfo method) =>
        method.CustomAttributes.Any(attribute =>
            MstestClassHooks.Contains(attribute.AttributeType.FullName, StringComparer.Ordinal)
            || TUnitHooks.Contains(attribute.AttributeType.FullName, StringComparer.Ordinal)
                && attribute.ConstructorArguments.Any(argument =>
                    Names(argument).Contains("Class", StringComparer.Ordinal)
                )
        );

    /// <summary>xUnit v3 が用意した属性か。collection の名前は、構築子か型の引数の型か文字列で決まる</summary>
    private static bool Standard(CustomAttributeData collection) =>
        collection.AttributeType.Namespace == "Xunit";

    /// <summary>collection の属性が構築子か型の引数で指す、定義の class</summary>
    private static IEnumerable<Type> Pointed(CustomAttributeData collection) =>
        collection
            .AttributeType.GetGenericArguments()
            .Concat(
                collection.ConstructorArguments.Select(argument => argument.Value).OfType<Type>()
            );

    /// <summary>テストの class と、その data source が作る object の、TUnit の data source の共有の名前</summary>
    /// <remarks>
    /// TUnit は data source の object の property にも data source の object を注入する。object の型は data source の method の中で決まるので宣言からは追えない。
    /// 定数でない data source のある class では、test class でない型のどの宣言も及ぶとみなす
    /// </remarks>
    private IEnumerable<string> Sharings(Type type)
    {
        CustomAttributeData[] declarations = [.. Chain(type).SelectMany(Declarations)];
        var builds = declarations.Any(attribute =>
            Implements(attribute.AttributeType, TUnitDataSource)
            && attribute.AttributeType.FullName?.StartsWith(
                TUnitArguments,
                StringComparison.Ordinal
            ) != true
        );
        return builds ? Sharings(declarations).Concat(injected) : [];
    }

    /// <summary>TUnit の ClassDataSource が指定した共有の名前</summary>
    private static IEnumerable<string> Sharings(IEnumerable<CustomAttributeData> declarations) =>
        declarations
            .Where(attribute =>
                attribute.AttributeType.FullName?.StartsWith(
                    TUnitClassDataSource,
                    StringComparison.Ordinal
                ) == true
            )
            .SelectMany(attribute => attribute.NamedArguments)
            .Where(argument => argument.MemberName == "Shared")
            .SelectMany(argument => Names(argument.TypedValue));

    /// <summary>型の宣言する、型、member、method と constructor の引数の属性</summary>
    private static IEnumerable<CustomAttributeData> Declarations(Type declaring) =>
        declaring
            .CustomAttributes.Concat(
                declaring.GetMembers(Declared).SelectMany(member => member.CustomAttributes)
            )
            .Concat(
                declaring
                    .GetConstructors(Declared)
                    .Cast<MethodBase>()
                    .Concat(declaring.GetMethods(Declared))
                    .SelectMany(method => method.GetParameters())
                    .SelectMany(parameter => parameter.CustomAttributes)
            );

    /// <summary>object を除く、型とその基底の型</summary>
    private static IEnumerable<Type> Chain(Type type)
    {
        for (
            Type? current = type;
            current is not null && current != typeof(object);
            current = current.BaseType
        )
        {
            yield return current;
        }
    }

    /// <summary>型が指定の完全名の interface を実装するか</summary>
    private static bool Implements(Type type, string interfaceName) =>
        type.GetInterfaces()
            .Any(candidate =>
                (
                    candidate.IsGenericType ? candidate.GetGenericTypeDefinition() : candidate
                ).FullName == interfaceName
            );

    /// <summary>enum の値か enum の配列の値の名前</summary>
    private static IEnumerable<string> Names(CustomAttributeTypedArgument argument) =>
        argument.Value switch
        {
            ReadOnlyCollection<CustomAttributeTypedArgument> items => items.SelectMany(Names),
            { } value when argument.ArgumentType.IsEnum =>
            [
                Enum.GetName(argument.ArgumentType, value) ?? value.ToString() ?? "",
            ],
            _ => [],
        };
}
