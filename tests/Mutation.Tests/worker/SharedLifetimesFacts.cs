extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using static Mutation.Tests.SharedLifetimeSuite;

namespace Mutation.Tests;

/// <summary>fixture と hook を共有するテストを一つの単位にまとめる検査</summary>
public sealed class SharedLifetimesFacts
{
    /// <summary>test class の中で一度だけ作るものを共有するテストだけを、class ごとに一つの単位にすること</summary>
    /// <param name="source">テスト assembly の代役の source</param>
    /// <param name="units">単位の並び</param>
    [Test]
    [Arguments("public class A {} public class B {}", "A1 A2 B1 B2")]
    [Arguments(
        "public class A { [Before(HookType.Test)] public void Each() {} } public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments(
        "public class A { [Before(HookType.Class)] public static void Once() {} } public class B {}",
        "A1,A2 B1 B2"
    )]
    [Arguments(
        "public class Base { [After(HookType.Class)] public static void Once() {} } public class A : Base {} public class B {}",
        "A1,A2 B1 B2"
    )]
    [Arguments(
        "public class Hooks { [BeforeEvery(HookType.Class)] public static void Once(ClassHookContext context) {} } public class A {} public class B {}",
        "A1,A2 B1,B2"
    )]
    [Arguments(
        "public interface IReceiver : ILastTestInClassEventReceiver {} public class A {} public class B {}",
        "A1,A2 B1,B2"
    )]
    [Arguments(
        "public class A { [ClassDataSource<F>(Shared = SharedType.PerClass)] public required F Data { get; init; } [Test] public void Run() {} } public class B { [ClassDataSource<F>] public required F Data { get; init; } [Test] public void Run() {} }",
        "A1,A2 B1 B2"
    )]
    [Arguments(
        Wrapper
            + "public class A { [Test, MethodDataSource(\"Make\")] public void Run(Wrapper data) {} } public class B { [Test, Arguments(1)] public void Run(int data) {} }",
        "A1,A2 B1 B2"
    )]
    [Arguments(
        "public class A { [Test] public void Run() => TestContext.Current!.ClassContext.ToString(); } public class B {}",
        "A1,A2 B1,B2"
    )]
    [Arguments(
        "public class A { [ClassInitialize] public static void Once() {} } public class B {}",
        "A1,A2 B1 B2"
    )]
    [Arguments("public class A : Xunit.IClassFixture<F> {} public class B {}", "A1,A2 B1 B2")]
    [Arguments(
        "[Xunit.CollectionDefinition(\"x\")] public class X : Xunit.IClassFixture<F> {} [Xunit.Collection(\"x\")] public class A {} public class B {}",
        "A1,A2 B1 B2"
    )]
    [Arguments(
        "public class X : Xunit.IClassFixture<F> {} [Xunit.Collection<X>] public class A {} public class B {}",
        "A1,A2 B1 B2"
    )]
    public async Task Tests_sharing_a_class_lifetime_form_one_unit(string source, string units)
    {
        await Assert.That(Describe(source)).IsEqualTo($"{units} | ");
    }

    /// <summary>collection の fixture を共有する class を、collection の名前ごとに一つの単位にすること</summary>
    /// <param name="source">テスト assembly の代役の source</param>
    /// <param name="units">単位の並び</param>
    [Test]
    [Arguments(
        "[Xunit.Collection(\"x\")] public class A {} [Xunit.Collection(\"x\")] public class B {}",
        "A1,A2,B1,B2"
    )]
    [Arguments(
        "[Xunit.Collection(\"x\")] public class A {} [Xunit.Collection(\"y\")] public class B {}",
        "A1,A2 B1,B2"
    )]
    [Arguments("[Xunit.Collection(\"x\")] public class A {} public class B {}", "A1,A2 B1 B2")]
    [Arguments(
        "public class Named : System.Attribute, Xunit.v3.ICollectionAttribute {} [Xunit.Collection(\"x\")] public class A {} [Named] public class B {}",
        "A1,A2,B1,B2"
    )]
    public async Task Tests_sharing_a_collection_fixture_form_one_unit(string source, string units)
    {
        await Assert
            .That(
                Describe(
                    "[Xunit.CollectionDefinition(\"x\")] public class X : Xunit.ICollectionFixture<F> {} "
                        + source
                )
            )
            .IsEqualTo($"{units} | ");
    }

    /// <summary>属性の無い定義でも、collection の属性が型で指せば、その fixture を共有する class を一つの単位にすること</summary>
    [Test]
    public async Task Collections_named_by_type_need_no_definition_attribute()
    {
        await Assert
            .That(
                Describe(
                    "public class X : Xunit.ICollectionFixture<F> {} [Xunit.Collection<X>] public class A {} [Xunit.Collection<X>] public class B {}"
                )
            )
            .IsEqualTo("A1,A2,B1,B2 | ");
    }

    /// <summary>fixture の instance を共有する NUnit では、宣言が無くても class を一つの単位にし、managed でない file を読み飛ばすこと</summary>
    [Test]
    public async Task Frameworks_sharing_the_instance_keep_the_class_together()
    {
        await Assert
            .That(Describe("public class A {} public class B {}", ("nunit.framework.dll", [])))
            .IsEqualTo("A1,A2 B1,B2 | ");
    }

    /// <summary>この検査自身のテスト assembly と TUnit の配置には、class をまたぐ hook も class の hook も無いこと</summary>
    [Test]
    public async Task The_deployed_framework_alone_declares_no_lifetime()
    {
        await Assert
            .That(DeployedLifetimes.Read(typeof(SharedLifetimesFacts).Assembly.Location))
            .IsEqualTo(new DeployedLifetimes(false, false, false));
    }
}
