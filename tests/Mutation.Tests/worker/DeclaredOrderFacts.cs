extern alias mutationWorker;

using Mutation.Tests.OrderedSuite;
using Mutation.Tests.OrderedSuite.Nested;
using Mutation.Tests.SetUpScope;
using Mutation.Tests.SetUpScope.Inner;
using Mutation.Tests.SetUpScopeSibling;
using Mutation.Tests.UnorderedSuite;
using mutationWorker::Mutation.Protocol;
using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>NUnit の Order と MSTest の DependsOn で利用者が宣言した順を共有するテストを、一つの単位にまとめる検査</summary>
public sealed class DeclaredOrderFacts
{
    /// <summary>NUnit と MSTest の fixture の代役の全て</summary>
    private static readonly Type[] Fixtures =
    [
        typeof(FirstFixture),
        typeof(PlainFixture),
        typeof(NestedFixture),
        typeof(OtherFixture),
        typeof(MethodOrderedFixture),
        typeof(Dependent),
        typeof(Dependency),
        typeof(OuterFixture),
        typeof(InnerSetUp),
        typeof(InnerFixture),
        typeof(SiblingFixture),
    ];

    /// <summary>NUnit の class の Order は、名前空間の suite の fixture と入れ子の名前空間の fixture を一つの単位にし、ほかの名前空間の単位は変えないこと</summary>
    [Test]
    public async Task NUnit_class_order_joins_the_namespace_suite()
    {
        string[] ids =
        [
            Qualified(typeof(FirstFixture), "Run"),
            Qualified(typeof(OtherFixture), "Run"),
            $"{typeof(PlainFixture).FullName}(1).Run",
            Qualified(typeof(NestedFixture), "Run"),
            Qualified(typeof(OtherFixture), "Again"),
        ];

        await Assert
            .That(VstestUnits(ids, Fixtures))
            .IsEqualTo($"{ids[0]},{ids[2]},{ids[3]} {ids[1]},{ids[4]}");
        await Assert
            .That(VstestUnits(ids, [.. Fixtures.Except([typeof(FirstFixture)])]))
            .IsEqualTo($"{ids[0]} {ids[1]},{ids[4]} {ids[2]} {ids[3]}");
    }

    /// <summary>SetUpFixture の Order は一つ上の名前空間を一つの単位にし、名前の先頭だけが同じ名前空間を含めないこと</summary>
    [Test]
    public async Task NUnit_set_up_fixture_order_joins_the_parent_namespace()
    {
        string[] ids =
        [
            Qualified(typeof(OuterFixture), "Run"),
            Qualified(typeof(SiblingFixture), "Run"),
            Qualified(typeof(InnerFixture), "Run"),
        ];

        await Assert.That(VstestUnits(ids, Fixtures)).IsEqualTo($"{ids[0]},{ids[2]} {ids[1]}");
    }

    /// <summary>NUnit の method の Order は、テスト一件が単位の基盤でも fixture を一つの単位にすること</summary>
    [Test]
    public async Task NUnit_method_order_joins_the_fixture_even_for_single_test_units()
    {
        string[] ids =
        [
            Qualified(typeof(MethodOrderedFixture), "Run"),
            Qualified(typeof(OtherFixture), "Run"),
            Qualified(typeof(MethodOrderedFixture), "Again"),
            Qualified(typeof(OtherFixture), "Again"),
        ];
        var ordered = VstestTestHost.OrderScopes(Fixtures);

        await Assert
            .That(Units(ids, id => id, id => ordered(ClassOf(id))))
            .IsEqualTo($"{ids[0]},{ids[2]} {ids[1]} {ids[3]}");
    }

    /// <summary>MSTest の別の class への DependsOn は、依存する class と依存される class を一つの単位にすること</summary>
    [Test]
    public async Task MSTest_dependency_on_another_class_joins_both_classes()
    {
        string[] ids =
        [
            Qualified(typeof(Dependent), "Run"),
            Qualified(typeof(OtherFixture), "Run"),
            Qualified(typeof(Dependency), "Run"),
        ];

        await Assert.That(VstestUnits(ids, Fixtures)).IsEqualTo($"{ids[0]},{ids[2]} {ids[1]}");
    }

    /// <summary>test class の名前と method の名前からの、VSTest の完全名の代役</summary>
    private static string Qualified(Type testClass, string method) =>
        $"{testClass.FullName}.{method}";

    /// <summary>完全名から test class の部分</summary>
    private static string ClassOf(string id) => id[..id.LastIndexOf('.')];

    /// <summary>VSTest adapter と同じく test class を単位とし、NUnit と MSTest の宣言した順で併合した単位</summary>
    private static string VstestUnits(string[] ids, Type[] types)
    {
        var ordered = VstestTestHost.OrderScopes(types);
        return Units(ids, ClassOf, id => ordered(ClassOf(id)));
    }

    /// <summary>併合した単位を走らせる順に、単位を空白で、単位の中のテストを読点で区切った並び</summary>
    internal static string Units(
        string[] ids,
        Func<string, string> key,
        Func<string, IEnumerable<string>> scopes
    ) =>
        string.Join(
            ' ',
            WalkOrder
                .Arrange(
                    new WorkerRequest.SerialControl(ids),
                    UnitKeys.Fixed(WalkOrder.Merge(ids, key, scopes))
                )
                .Select(unit => string.Join(',', unit))
        );
}
