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

/// <summary>利用者が宣言した順を共有するテストを一つの単位にまとめる検査</summary>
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

    /// <summary>xUnit の TestCaseOrderer を、基底から継承したものと method のものを含めて test class に宣言すれば、class の全テストを一つの単位にすること</summary>
    [Test]
    [Arguments(typeof(CaseOrdered), true)]
    [Arguments(typeof(DerivedCaseOrdered), true)]
    [Arguments(typeof(MethodCaseOrdered), true)]
    [Arguments(typeof(Unordered), false)]
    public async Task Xunit_case_orderer_on_the_class_joins_the_class(Type testClass, bool joined)
    {
        string[] ids = [$"{testClass.Name}.A", $"{testClass.Name}.B"];

        await Assert
            .That(Units(ids, id => id, _ => XunitTestHost.OrderScopes(testClass, [], [])))
            .IsEqualTo(string.Join(joined ? ',' : ' ', ids));
    }

    /// <summary>collection の定義か assembly の TestCaseOrderer は、順を宣言しない test class も一つの単位にすること</summary>
    [Test]
    public async Task Xunit_case_orderer_on_the_collection_or_assembly_joins_the_class()
    {
        string[] ids = ["Unordered.A", "Unordered.B"];
        var orderer = typeof(OrderedDefinition).CustomAttributes;

        await Assert
            .That(
                Units(
                    ids,
                    id => id,
                    _ =>
                        XunitTestHost.OrderScopes(
                            typeof(Unordered),
                            [typeof(OrderedDefinition)],
                            []
                        )
                )
            )
            .IsEqualTo("Unordered.A,Unordered.B");
        await Assert
            .That(
                Units(ids, id => id, _ => XunitTestHost.OrderScopes(typeof(Unordered), [], orderer))
            )
            .IsEqualTo("Unordered.A,Unordered.B");
    }

    /// <summary>assembly の TestCollectionOrderer は全テストを一つの単位にし、宣言が無ければ class の違うテストを分けたままにすること</summary>
    [Test]
    public async Task Xunit_collection_orderer_joins_every_test()
    {
        string[] ids = ["Unordered.A", "CaseOrdered.A", "Unordered.B"];
        var classes = new Dictionary<string, Type>
        {
            ["Unordered"] = typeof(Unordered),
            ["CaseOrdered"] = typeof(CaseOrdered),
        };
        var orderer = typeof(CollectionOrderedAssembly).CustomAttributes;

        await Assert
            .That(
                Units(
                    ids,
                    id => id,
                    id => XunitTestHost.OrderScopes(classes[id[..id.IndexOf('.')]], [], orderer)
                )
            )
            .IsEqualTo(string.Join(',', ids));
        await Assert
            .That(
                Units(
                    ids,
                    id => id,
                    id => XunitTestHost.OrderScopes(classes[id[..id.IndexOf('.')]], [], [])
                )
            )
            .IsEqualTo("Unordered.A CaseOrdered.A Unordered.B");
    }

    /// <summary>TUnit の NotInParallel で Order を指定した列は、列の全テストを class をまたいで一つの単位にし、Order の無い列は単位を変えないこと</summary>
    [Test]
    public async Task TUnit_ordered_not_in_parallel_joins_the_lane()
    {
        var units = TUnitUnits(
            typeof(LaneFirst),
            typeof(CalmFirst),
            typeof(LaneSecond),
            typeof(CalmSecond),
            typeof(LaneUnordered),
            typeof(GlobalUnordered)
        );

        await Assert
            .That(units)
            .IsEqualTo("LaneFirst,LaneSecond,LaneUnordered CalmFirst CalmSecond GlobalUnordered");
    }

    /// <summary>NotInParallel から派生した属性は構築子で key と Order を決めうるので、Order の無い列を含む全ての NotInParallel のテストと一つの単位にすること</summary>
    [Test]
    public async Task TUnit_derived_not_in_parallel_joins_every_not_in_parallel_test()
    {
        await Assert
            .That(TUnitUnits(typeof(DerivedFirst), typeof(DerivedSecond)))
            .IsEqualTo("DerivedFirst,DerivedSecond");
        await Assert
            .That(
                TUnitUnits(
                    typeof(CalmFirst),
                    typeof(GroupLate),
                    typeof(DerivedFirst),
                    typeof(GlobalUnordered)
                )
            )
            .IsEqualTo("CalmFirst,DerivedFirst,GlobalUnordered GroupLate");
    }

    /// <summary>ParallelGroup に Order を指定した group があれば group に属する全テストを一つの単位にし、無ければ単位を変えないこと</summary>
    [Test]
    public async Task TUnit_ordered_parallel_groups_join_every_grouped_test()
    {
        await Assert
            .That(TUnitUnits(typeof(GroupEarly), typeof(CalmFirst), typeof(GroupLate)))
            .IsEqualTo("GroupEarly,GroupLate CalmFirst");
        await Assert
            .That(TUnitUnits(typeof(GroupLate), typeof(GroupOther)))
            .IsEqualTo("GroupLate GroupOther");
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

    /// <summary>test class を一意識別子とし、TUnit の宣言した順で併合した単位</summary>
    private static string TUnitUnits(params Type[] classes)
    {
        var lanes = PlatformTestHost.TUnitOrderScopes(
            classes.ToDictionary(type => type.Name, type => type.CustomAttributes.ToArray())
        );
        return Units([.. classes.Select(type => type.Name)], id => id, id => lanes[id]);
    }

    /// <summary>併合した単位を走らせる順に、単位を空白で、単位の中のテストを読点で区切った並び</summary>
    private static string Units(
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

    /// <summary>test class の中の順を宣言した xUnit の test class</summary>
    [Xunit.TestCaseOrderer]
    public class CaseOrdered
    {
        /// <summary>走った回数</summary>
        protected int Runs { get; set; }

        /// <summary>テストの代役</summary>
        public void A() => Runs++;
    }

    /// <summary>基底から順の宣言を継承した xUnit の test class</summary>
    public sealed class DerivedCaseOrdered : CaseOrdered
    {
        /// <summary>派生の class で宣言したテストの代役</summary>
        public void B() => Runs++;
    }

    /// <summary>method に順を宣言した xUnit の test class</summary>
    public sealed class MethodCaseOrdered
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>順を宣言したテストの代役</summary>
        [Xunit.TestCaseOrderer]
        public void A() => Runs++;
    }

    /// <summary>順を宣言しない xUnit の test class</summary>
    public sealed class Unordered
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void A() => Runs++;
    }

    /// <summary>test class の中の順を宣言した collection の定義。assembly の属性の代役にも使う</summary>
    [Xunit.TestCaseOrderer]
    public sealed class OrderedDefinition
    {
        /// <summary>使った回数</summary>
        public int Uses { get; private set; }

        /// <summary>定義の member の代役</summary>
        public void Use() => Uses++;
    }

    /// <summary>collection の間の順を宣言した assembly の属性の代役</summary>
    [Xunit.TestCollectionOrderer]
    public sealed class CollectionOrderedAssembly
    {
        /// <summary>使った回数</summary>
        public int Uses { get; private set; }

        /// <summary>assembly の member の代役</summary>
        public void Use() => Uses++;
    }

    /// <summary>Order を指定した列の最初の TUnit の class</summary>
    [NotInParallel("lane", Order = 1)]
    public sealed class LaneFirst;

    /// <summary>Order を指定した列の二番目の TUnit の class</summary>
    [NotInParallel("lane", Order = 2)]
    public sealed class LaneSecond;

    /// <summary>Order を指定した列に Order を指定せずに入る TUnit の class</summary>
    [NotInParallel("lane")]
    public sealed class LaneUnordered;

    /// <summary>Order の無い列の TUnit の class</summary>
    [NotInParallel("calm")]
    public sealed class CalmFirst;

    /// <summary>Order の無い列の別の TUnit の class</summary>
    [NotInParallel("calm")]
    public sealed class CalmSecond;

    /// <summary>key も Order も無い NotInParallel の TUnit の class</summary>
    [NotInParallel]
    public sealed class GlobalUnordered;

    /// <summary>派生した NotInParallel の列の TUnit の class</summary>
    [SerialLane]
    public sealed class DerivedFirst;

    /// <summary>派生した NotInParallel の列の別の TUnit の class</summary>
    [SerialLane]
    public sealed class DerivedSecond;

    /// <summary>Order を指定した group の TUnit の class</summary>
    [ParallelGroup("early", Order = 1)]
    public sealed class GroupEarly;

    /// <summary>Order を指定しない group の TUnit の class</summary>
    [ParallelGroup("late")]
    public sealed class GroupLate;

    /// <summary>Order を指定しない別の group の TUnit の class</summary>
    [ParallelGroup("other")]
    public sealed class GroupOther;

    /// <summary>構築子で列を決める、NotInParallel から派生した属性</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Major Code Smell",
        "S3993",
        Justification = "TUnit0028 が、TUnit の属性の使い方を派生で決め直すことを禁じる"
    )]
    public sealed class SerialLaneAttribute() : NotInParallelAttribute("derived");
}
