using System.Reflection;

namespace Mutation.Worker;

/// <summary>テストをまたいで状態を持ち越す fixture と hook の寿命</summary>
/// <remarks>
/// test class か collection の中で一度だけ作る fixture と hook は、それを共有するテストを一つの単位にまとめれば、単位ごとの実行でも寿命が揃う。
/// 単位を分けると、変異が fixture の object に残した状態で後のテストが失敗する検出を見逃す。
/// 単位の外で一度だけ作るものは単位ごとの実行で作り直されるので、共有するテストを証明に使わない
/// </remarks>
public sealed partial class SharedLifetimes
{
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

    /// <summary>assembly の全テストが共有する fixture を宣言する xUnit v3 の属性の interface の完全名</summary>
    private const string XunitAssemblyFixture = "Xunit.v3.IAssemblyFixtureAttribute";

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
            TypeDeclarations.Implements(attribute.AttributeType, XunitAssemblyFixture)
        );
        customCollections = types
            .SelectMany(type => type.CustomAttributes)
            .Any(attribute =>
                TypeDeclarations.Implements(attribute.AttributeType, XunitCollection)
                && !Standard(attribute)
            );
        var definitions = Definitions(types);
        collectionFixtures =
            customCollections
            || types
                .Concat(definitions)
                .Any(type => TypeDeclarations.Implements(type, XunitCollectionFixture));
        classFixtureDefinitions =
            customCollections
            || definitions.Any(type => TypeDeclarations.Implements(type, XunitClassFixture));
        var suites = types
            .Where(type =>
                type.GetMethods()
                    .Any(method =>
                        method.CustomAttributes.Any(attribute => WalkOrder.Is(attribute, TUnitTest))
                    )
            )
            .SelectMany(TypeDeclarations.Chain)
            .ToHashSet();
        injected =
        [
            .. types
                .Where(type => !suites.Contains(type))
                .SelectMany(type => Sharings(TypeDeclarations.Declarations(type))),
        ];
        if (deployed.SharedData)
        {
            injected.Add(nameof(deployed.SharedData));
        }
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
            || TypeDeclarations.Implements(type, XunitClassFixture)
            || classFixtureDefinitions && collection is not null
            || Sharings(type).Contains(PerClass, StringComparer.Ordinal)
            || TypeDeclarations
                .Chain(type)
                .SelectMany(declaring => declaring.GetMethods(TypeDeclarations.Declared))
                .Any(ClassHook)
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
                TypeDeclarations
                    .Chain(type)
                    .SelectMany(TypeDeclarations.Declarations)
                    .Any(attribute => WalkOrder.Is(attribute, TUnitDependsOn))
                || Sharings(type).Any(sharing => sharing is not (Unshared or PerClass))
            );

    /// <summary>test class に一度だけ走る hook か</summary>
    private static bool ClassHook(MethodInfo method) =>
        method.CustomAttributes.Any(attribute =>
            MstestClassHooks.Contains(attribute.AttributeType.FullName, StringComparer.Ordinal)
            || TUnitHooks.Contains(attribute.AttributeType.FullName, StringComparer.Ordinal)
                && attribute.ConstructorArguments.Any(argument =>
                    TypeDeclarations.Names(argument).Contains("Class", StringComparer.Ordinal)
                )
        );

    /// <summary>テストの class と、その data source が作る object の、TUnit の data source の共有の名前</summary>
    /// <remarks>
    /// TUnit は data source の object の property にも data source の object を注入する。object の型は data source の method の中で決まるので宣言からは追えない。
    /// 定数でない data source のある class では、test class でない型のどの宣言も及ぶとみなす
    /// </remarks>
    private IEnumerable<string> Sharings(Type type)
    {
        CustomAttributeData[] declarations =
        [
            .. TypeDeclarations.Chain(type).SelectMany(TypeDeclarations.Declarations),
        ];
        var builds = declarations.Any(attribute =>
            TypeDeclarations.Implements(attribute.AttributeType, TUnitDataSource)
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
            .SelectMany(argument => TypeDeclarations.Names(argument.TypedValue));
}
