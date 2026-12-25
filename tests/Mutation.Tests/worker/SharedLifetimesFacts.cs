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
    /// <summary>テスト assembly の代役の source に続ける、fixture の代役と、xUnit v3 の宣言と同じ完全名の型</summary>
    private const string Shared = """
        public class F {}
        namespace Xunit
        {
            public interface IClassFixture<T> {}
            public interface ICollectionFixture<T> {}
            public class CollectionDefinitionAttribute(string name) : System.Attribute {}
            public class CollectionAttribute(string name) : System.Attribute, v3.ICollectionAttribute {}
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
    [Arguments("public class A { [Before(HookType.Test)] public void Each() {} } public class B {}", "A1 A2 B1 B2")]
    [Arguments("public class A { [Before(HookType.Class)] public static void Once() {} } public class B {}", "A1,A2 B1 B2")]
    [Arguments("public class Base { [After(HookType.Class)] public static void Once() {} } public class A : Base {} public class B {}", "A1,A2 B1 B2")]
    [Arguments("public class Hooks { [BeforeEvery(HookType.Class)] public static void Once(ClassHookContext context) {} } public class A {} public class B {}", "A1,A2 B1,B2")]
    [Arguments("public interface IReceiver : ILastTestInClassEventReceiver {} public class A {} public class B {}", "A1,A2 B1,B2")]
    [Arguments("public class A { [ClassDataSource<F>(Shared = SharedType.PerClass)] public required F Data { get; init; } } public class B { [ClassDataSource<F>] public required F Data { get; init; } }", "A1,A2 B1 B2")]
    [Arguments("public class A { [ClassInitialize] public static void Once() {} } public class B {}", "A1,A2 B1 B2")]
    [Arguments("public class A : Xunit.IClassFixture<F> {} public class B {}", "A1,A2 B1 B2")]
    [Arguments("[Xunit.CollectionDefinition(\"x\")] public class X : Xunit.IClassFixture<F> {} [Xunit.Collection(\"x\")] public class A {} public class B {}", "A1,A2 B1 B2")]
    public async Task Tests_sharing_a_class_lifetime_form_one_unit(string source, string units)
    {
        await Assert.That(Describe(source)).IsEqualTo($"{units} | ");
    }

    /// <summary>collection の fixture を共有する class を、collection の名前ごとに一つの単位にすること</summary>
    /// <param name="source">テスト assembly の代役の source</param>
    /// <param name="units">単位の並び</param>
    [Test]
    [Arguments("[Xunit.Collection(\"x\")] public class A {} [Xunit.Collection(\"x\")] public class B {}", "A1,A2,B1,B2")]
    [Arguments("[Xunit.Collection(\"x\")] public class A {} [Xunit.Collection(\"y\")] public class B {}", "A1,A2 B1,B2")]
    [Arguments("[Xunit.Collection(\"x\")] public class A {} public class B {}", "A1,A2 B1 B2")]
    [Arguments("public class Named : System.Attribute, Xunit.v3.ICollectionAttribute {} [Xunit.Collection(\"x\")] public class A {} [Named] public class B {}", "A1,A2,B1,B2")]
    public async Task Tests_sharing_a_collection_fixture_form_one_unit(string source, string units)
    {
        await Assert.That(Describe("[Xunit.CollectionDefinition(\"x\")] public class X : Xunit.ICollectionFixture<F> {} " + source)).IsEqualTo($"{units} | ");
    }

    /// <summary>単位の外で一度だけ作るものを共有しうるテストを、証明から外すこと</summary>
    /// <param name="source">テスト assembly の代役の source</param>
    /// <param name="shared">単位の外で状態を共有するテスト</param>
    [Test]
    [Arguments("public class Hooks { [Before(HookType.Assembly)] public static void Once() {} } public class A {} public class B {}", "A1 A2 B1 B2")]
    [Arguments("public class Hooks { [AfterEvery(HookType.TestSession)] public static void Once(TestSessionContext context) {} } public class A {} public class B {}", "A1 A2 B1 B2")]
    [Arguments("public interface IReceiver : IFirstTestInTestSessionEventReceiver {} public class A {} public class B {}", "A1 A2 B1 B2")]
    [Arguments("public class A { [ClassDataSource<F>(Shared = SharedType.PerTestSession)] public required F Data { get; init; } } public class B {}", "A1 A2")]
    [Arguments("public class Outer { [ClassDataSource<F>(Shared = SharedType.PerAssembly)] public required F Data { get; init; } } public class A { [ClassDataSource(typeof(Outer))] public required Outer Data { get; init; } } public class B {}", "A1 A2")]
    [Arguments("public class A { [DependsOn<B>] public void Run() {} } public class B {}", "A1 A2")]
    [Arguments("public class Hooks { [AssemblyCleanup] public static void Once() {} } public class A {} public class B {}", "A1 A2 B1 B2")]
    [Arguments("[assembly: Xunit.AssemblyFixture(typeof(F))] public class A {} public class B {}", "A1 A2 B1 B2")]
    [Arguments("[NUnit.Framework.SetUpFixture] public class Root {} public class A {} public class B {}", "A1 A2 B1 B2")]
    [Arguments("namespace Other { [NUnit.Framework.SetUpFixture] public class Root {} } public class A {} public class B {}", "")]
    public async Task Tests_sharing_a_wider_lifetime_are_not_evidence(string source, string shared)
    {
        await Assert.That(Describe(source)).IsEqualTo($"A1 A2 B1 B2 | {shared}");
    }

    /// <summary>fixture の instance を共有する NUnit では、宣言が無くても class を一つの単位にし、managed でない file を読み飛ばすこと</summary>
    [Test]
    public async Task Frameworks_sharing_the_instance_keep_the_class_together()
    {
        await Assert.That(Describe("public class A {} public class B {}", "nunit.framework.dll")).IsEqualTo("A1,A2 B1,B2 | ");
    }

    /// <summary>この検査自身のテスト assembly と TUnit の配置には、class をまたぐ hook も class の hook も無いこと</summary>
    [Test]
    public async Task The_deployed_framework_alone_declares_no_lifetime()
    {
        await Assert.That(DeployedLifetimes.Read(AppContext.BaseDirectory)).IsEqualTo(new DeployedLifetimes(false, false));
    }

    /// <summary>単位を空白で、単位の中のテストを読点で区切った並びと、単位の外で状態を共有するテスト</summary>
    private static string Describe(string source, params string[] files)
    {
        var directory = Directory.CreateTempSubdirectory("shared-lifetimes");
        var context = new AssemblyLoadContext("shared-lifetimes", isCollectible: true);
        try
        {
            foreach (var file in files)
            {
                File.WriteAllText(Path.Combine(directory.FullName, file), "");
            }

            var path = Path.Combine(directory.FullName, "Suite.dll");
            var tree = CSharpSyntaxTree.ParseText($"using TUnit.Core; using TUnit.Core.Interfaces; using Microsoft.VisualStudio.TestTools.UnitTesting; {source} {Shared}");
            var emitted = CSharpCompilation.Create("Suite", [tree], Snippet.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(path);
            if (!emitted.Success)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, emitted.Diagnostics));
            }

            using var image = new MemoryStream(File.ReadAllBytes(path));
            var assembly = context.LoadFromStream(image);
            var lifetimes = new SharedLifetimes(assembly.GetTypes(), assembly.CustomAttributes, DeployedLifetimes.Read(directory.FullName));
            string[] ids = ["A1", "A2", "B1", "B2"];
            var key = WalkOrder.Merge(ids, id => id, id => lifetimes.Scopes(assembly.GetType(id[..1]), id[..1]));
            var units = WalkOrder.Arrange(new WorkerRequest.SerialControl(ids), UnitKeys.Fixed(key));
            return string.Join(' ', units.Select(unit => string.Join(',', unit))) + " | " + string.Join(' ', ids.Where(id => lifetimes.Outlive(assembly.GetType(id[..1]), id[..1])));
        }
        finally
        {
            context.Unload();
            directory.Delete(recursive: true);
        }
    }
}
