extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;
using DiscoveredTest = mutationWorker::Mutation.Worker.DiscoveredTest;

namespace Mutation.Tests;

/// <summary>名簿から除く TUnit の明示テストの判別の検査</summary>
public sealed class TUnitExplicitFacts
{
    /// <summary>入れ子の class と constructor の引数の付いた class 名から class か method の <c>[Explicit]</c> を見分けること</summary>
    [Test]
    [Arguments(typeof(ExplicitFixture), "Run", true)]
    [Arguments(typeof(DerivedFromExplicitFixture), "Again", true)]
    [Arguments(typeof(OrdinaryFixture), "Marked", true)]
    [Arguments(typeof(OrdinaryFixture), "Plain", false)]
    [Arguments(typeof(DerivedFromOrdinaryFixture), "Marked", true)]
    [Arguments(typeof(DerivedFromOrdinaryFixture), "Own", false)]
    public async Task Explicit_class_or_method_is_marked(Type fixture, string method, bool marked)
    {
        var name = fixture.FullName!;
        var explicitTests = Bound();

        await Assert
            .That(
                explicitTests.Marks(
                    new DiscoveredTest("u", method) { Type = name, Method = method }
                )
            )
            .IsEqualTo(marked);
        await Assert
            .That(
                explicitTests.Marks(
                    new DiscoveredTest("u", method)
                    {
                        Type = name + "(System.Int32)",
                        Method = method,
                    }
                )
            )
            .IsEqualTo(marked);
    }

    /// <summary>位置を引けないテストは通常のテストとみなすこと</summary>
    [Test]
    public async Task Unresolvable_location_is_ordinary()
    {
        var explicitTests = Bound();
        await Assert.That(explicitTests.Marks(new DiscoveredTest("u", "Run"))).IsFalse();
        await Assert
            .That(
                explicitTests.Marks(
                    new DiscoveredTest("u", "Run")
                    {
                        Type = "Mutation.Tests.Absent",
                        Method = "Run",
                    }
                )
            )
            .IsFalse();
        await Assert
            .That(
                explicitTests.Marks(
                    new DiscoveredTest("u", "Marked") { Type = typeof(OrdinaryFixture).FullName }
                )
            )
            .IsFalse();
    }

    /// <summary>
    /// このテスト assembly への束縛
    /// 型の解決を蓄えるので並列のテストで共有しない束縛
    /// </summary>
    private static TUnitExplicit Bound() =>
        TUnitExplicit.Bind(typeof(TUnitExplicitFacts).Assembly)!;

    /// <summary>TUnit を参照しない assembly には束縛しないこと</summary>
    [Test]
    public async Task Assembly_without_TUnit_is_not_bound() =>
        await Assert.That(TUnitExplicit.Bind(typeof(TUnitExplicit).Assembly)).IsNull();

    /// <summary>class ごと明示のテスト</summary>
    [Explicit]
    public class ExplicitFixture
    {
        /// <summary>走った回数</summary>
        protected int Runs { get; set; }

        /// <summary>class の明示を受けるテスト</summary>
        public void Run() => Runs++;
    }

    /// <summary>基底から明示を継承した class のテスト</summary>
    public sealed class DerivedFromExplicitFixture : ExplicitFixture
    {
        /// <summary>基底の class の明示を受けるテスト</summary>
        public void Again() => Runs++;
    }

    /// <summary>method だけ明示のテスト</summary>
    public class OrdinaryFixture
    {
        /// <summary>走った回数</summary>
        protected int Runs { get; set; }

        /// <summary>明示のテスト</summary>
        [Explicit]
        public void Marked() => Runs++;

        /// <summary>通常のテスト</summary>
        public void Plain() => Runs++;
    }

    /// <summary>明示の method を基底から受け継いだ class のテスト</summary>
    public sealed class DerivedFromOrdinaryFixture : OrdinaryFixture
    {
        /// <summary>派生の class で宣言した通常のテスト</summary>
        public void Own() => Runs++;
    }
}
