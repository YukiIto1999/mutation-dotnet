using Microsoft.CodeAnalysis;
using static Mutation.Tests.SharedLifetimeSuite;

namespace Mutation.Tests;

/// <summary>単位の外で一度だけ作るものを共有しうるテストを、証明から外す検査</summary>
public sealed class SharedLifetimesEvidenceFacts
{
    /// <summary>単位の外で一度だけ作るものを共有しうるテストを、証明から外すこと</summary>
    /// <param name="source">テスト assembly の代役の source</param>
    /// <param name="shared">単位の外で状態を共有するテスト</param>
    [Test]
    [Arguments(
        "public class Hooks { [Before(HookType.Assembly)] public static void Once() {} } public class A {} public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments(
        "public class Hooks { [AfterEvery(HookType.TestSession)] public static void Once(TestSessionContext context) {} } public class A {} public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments(
        "public interface IReceiver : IFirstTestInTestSessionEventReceiver {} public class A {} public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments(
        "public class A { [ClassDataSource<F>(Shared = SharedType.PerTestSession)] public required F Data { get; init; } } public class B {}",
        "A1 A2"
    )]
    [Arguments(
        "public class Outer { [ClassDataSource<F>(Shared = SharedType.PerAssembly)] public required F Data { get; init; } } public class A { [ClassDataSource(typeof(Outer))] public required Outer Data { get; init; } [Test] public void Run() {} } public class B {}",
        "A1 A2"
    )]
    [Arguments(
        "public class A { [Test] public void Run() => TestSessionContext.Current!.ToString(); } public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments(
        "public class A { [Test] public void Run() => TestContext.Current!.Dependencies.GetTests(\"Run\"); } public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments("public class A { [DependsOn<B>] public void Run() {} } public class B {}", "A1 A2")]
    [Arguments(
        "public class Hooks { [AssemblyCleanup] public static void Once() {} } public class A {} public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments(
        "[assembly: Xunit.AssemblyFixture(typeof(F))] public class A {} public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments(
        "[NUnit.Framework.SetUpFixture] public class Root {} public class A {} public class B {}",
        "A1 A2 B1 B2"
    )]
    [Arguments(
        "namespace Other { [NUnit.Framework.SetUpFixture] public class Root {} } public class A {} public class B {}",
        ""
    )]
    public async Task Tests_sharing_a_wider_lifetime_are_not_evidence(string source, string shared)
    {
        await Assert.That(Describe(source)).IsEqualTo($"A1 A2 B1 B2 | {shared}");
    }

    /// <summary>テスト assembly の外の型が TUnit の data source の object を共有しうるなら、data source のある class だけを証明から外すこと</summary>
    [Test]
    public async Task Sharing_declared_in_another_assembly_reaches_classes_with_data_sources()
    {
        var source =
            "public class A { [Test, MethodDataSource(\"Make\")] public void Run(object data) {} } public class B { [Test] public void Run() {} }";

        await Assert
            .That(Describe(source, ("Library.dll", Compile("Library", Wrapper))))
            .IsEqualTo("A1 A2 B1 B2 | A1 A2");
    }

    /// <summary>xUnit v3 の、全テストで共有する key と value の置き場を得る呼び出しがあれば、全テストを証明から外すこと</summary>
    [Test]
    public async Task Obtaining_the_shared_storage_of_the_framework_reaches_every_class()
    {
        var framework = Compile(
            "xunit.v3.core",
            "namespace Xunit { public interface ITestContext { System.Collections.Generic.Dictionary<string, object> KeyValueStorage { get; } } }"
        );
        var library = Compile(
            "Library",
            "public class Cache { public object Get(Xunit.ITestContext context) => context.KeyValueStorage[\"key\"]; }",
            MetadataReference.CreateFromImage(framework)
        );

        await Assert
            .That(Describe("public class A {} public class B {}", ("xunit.v3.core.dll", framework)))
            .IsEqualTo("A1 A2 B1 B2 | ");
        await Assert
            .That(Describe("public class A {} public class B {}", ("Library.dll", library)))
            .IsEqualTo("A1 A2 B1 B2 | A1 A2 B1 B2");
    }

    /// <summary>metadata の壊れた assembly は何を宣言しているか分からないので、全テストを証明から外すこと</summary>
    [Test]
    public async Task Unreadable_metadata_is_not_ignored()
    {
        var library = Compile("Library", Wrapper);
        library.AsSpan(library.AsSpan().IndexOf("BSJB"u8), 4).Clear();

        await Assert
            .That(Describe("public class A {} public class B {}", ("Library.dll", library)))
            .IsEqualTo("A1,A2 B1,B2 | A1 A2 B1 B2");
    }
}
