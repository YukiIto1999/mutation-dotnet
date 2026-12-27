extern alias mutationWorker;

using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using mutationWorker::Mutation.Protocol;
using mutationWorker::Mutation.Worker;

namespace Mutation.Tests;

/// <summary>fixture と hook を共有するテストを一つの単位にまとめ、単位の外の共有を証明から外す検査</summary>
/// <remarks>テスト assembly の代役の A と B に二件ずつのテストがあるとみなし、単位の並びと、単位の外で状態を共有するテストを求める</remarks>
public sealed class SharedLifetimesFacts
{
    /// <summary>TUnit が data source の object を class の全テストで共有して注入する、test class でない型の代役の source</summary>
    private const string Wrapper =
        "public class Data {} public class Wrapper { [ClassDataSource<Data>(Shared = SharedType.PerClass)] public required Data Data { get; init; } } ";

    /// <summary>テスト assembly の代役の source に続ける、fixture の代役と、xUnit v3 の宣言と同じ完全名の型</summary>
    private const string Shared = """
        public class F {}
        namespace Xunit
        {
            public interface IClassFixture<T> {}
            public interface ICollectionFixture<T> {}
            public class CollectionDefinitionAttribute(string name) : System.Attribute {}
            public class CollectionAttribute(string name) : System.Attribute, v3.ICollectionAttribute {}
            public class CollectionAttribute<T> : System.Attribute, v3.ICollectionAttribute {}
            [System.AttributeUsage(System.AttributeTargets.Assembly)] public class AssemblyFixtureAttribute(System.Type type) : System.Attribute, v3.IAssemblyFixtureAttribute {}
        }
        namespace Xunit.v3
        {
            public interface ICollectionAttribute {}
            public interface IAssemblyFixtureAttribute {}
        }
        """;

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

    /// <summary>fixture の instance を共有する NUnit では、宣言が無くても class を一つの単位にし、managed でない file を読み飛ばすこと</summary>
    [Test]
    public async Task Frameworks_sharing_the_instance_keep_the_class_together()
    {
        await Assert
            .That(Describe("public class A {} public class B {}", ("nunit.framework.dll", [])))
            .IsEqualTo("A1,A2 B1,B2 | ");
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

    /// <summary>この検査自身のテスト assembly と TUnit の配置には、class をまたぐ hook も class の hook も無いこと</summary>
    [Test]
    public async Task The_deployed_framework_alone_declares_no_lifetime()
    {
        await Assert
            .That(DeployedLifetimes.Read(typeof(SharedLifetimesFacts).Assembly.Location))
            .IsEqualTo(new DeployedLifetimes(false, false, false));
    }

    /// <summary>単位を空白で、単位の中のテストを読点で区切った並びと、単位の外で状態を共有するテスト</summary>
    private static string Describe(string source, params (string Name, byte[] Content)[] files)
    {
        var directory = Directory.CreateTempSubdirectory("shared-lifetimes");
        var context = new AssemblyLoadContext("shared-lifetimes", isCollectible: true);
        try
        {
            foreach (var (name, content) in files)
            {
                File.WriteAllBytes(Path.Combine(directory.FullName, name), content);
            }

            var path = Path.Combine(directory.FullName, "Suite.dll");
            var suite = Compile("Suite", source + Shared);
            File.WriteAllBytes(path, suite);
            using var image = new MemoryStream(suite);
            var assembly = context.LoadFromStream(image);
            var lifetimes = new SharedLifetimes(
                assembly.GetTypes(),
                assembly.CustomAttributes,
                DeployedLifetimes.Read(path)
            );
            string[] ids = ["A1", "A2", "B1", "B2"];
            var key = WalkOrder.Merge(
                ids,
                id => id,
                id => lifetimes.Scopes(assembly.GetType(id[..1]), id[..1])
            );
            var units = WalkOrder.Arrange(
                new WorkerRequest.SerialControl(ids),
                UnitKeys.Fixed(key)
            );
            return string.Join(' ', units.Select(unit => string.Join(',', unit)))
                + " | "
                + string.Join(
                    ' ',
                    ids.Where(id => lifetimes.Outlive(assembly.GetType(id[..1]), id[..1]))
                );
        }
        finally
        {
            context.Unload();
            directory.Delete(recursive: true);
        }
    }

    /// <summary>TUnit と MSTest の名前空間を using した source からの assembly</summary>
    private static byte[] Compile(string name, string source, params MetadataReference[] references)
    {
        var tree = CSharpSyntaxTree.ParseText(
            $"using TUnit.Core; using TUnit.Core.Interfaces; using Microsoft.VisualStudio.TestTools.UnitTesting; {source}"
        );
        using var image = new MemoryStream();
        var emitted = CSharpCompilation
            .Create(
                name,
                [tree],
                [.. Snippet.References, .. references],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            )
            .Emit(image);
        return emitted.Success
            ? image.ToArray()
            : throw new InvalidOperationException(
                string.Join(Environment.NewLine, emitted.Diagnostics)
            );
    }
}
