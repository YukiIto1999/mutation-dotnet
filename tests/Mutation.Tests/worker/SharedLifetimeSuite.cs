extern alias mutationWorker;

using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using mutationWorker::Mutation.Protocol;
using mutationWorker::Mutation.Worker;

namespace Mutation.Tests;

/// <summary>fixture と hook の共有の検査が使うテスト assembly の代役とその単位の並び</summary>
/// <remarks>テスト assembly の代役の A と B に二件ずつのテストがあるとみなして単位の並びと単位の外で状態を共有するテストを求める処理</remarks>
internal static class SharedLifetimeSuite
{
    /// <summary>test class ではない型の代役の source (TUnit が data source の object を class の全テストで共有して注入)</summary>
    internal const string Wrapper =
        "public class Data {} public class Wrapper { [ClassDataSource<Data>(Shared = SharedType.PerClass)] public required Data Data { get; init; } } ";

    /// <summary>テスト assembly の代役の source に続けるもの (fixture の代役・xUnit v3 の宣言と同じ完全名の型)</summary>
    internal const string Shared = """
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

    /// <summary>単位を空白で区切り単位の中のテストを読点で区切った並びと単位の外で状態を共有するテスト</summary>
    internal static string Describe(string source, params (string Name, byte[] Content)[] files)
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
    internal static byte[] Compile(
        string name,
        string source,
        params MetadataReference[] references
    )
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
