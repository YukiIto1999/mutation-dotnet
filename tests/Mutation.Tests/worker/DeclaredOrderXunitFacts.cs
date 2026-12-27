extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;
using static Mutation.Tests.DeclaredOrderFacts;

namespace Mutation.Tests;

/// <summary>xUnit の TestCaseOrderer と TestCollectionOrderer の宣言が共有する順を、一つの単位にまとめる検査</summary>
public sealed class DeclaredOrderXunitFacts
{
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
}
