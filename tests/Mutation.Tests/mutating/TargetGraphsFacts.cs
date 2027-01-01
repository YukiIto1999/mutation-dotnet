using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>MSBuild の project 参照から対象とテストが依存する project を導出する処理の検査</summary>
public sealed class TargetGraphsFacts
{
    /// <summary>project を置くための存在しない directory</summary>
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "target-graphs-facts");

    /// <summary>
    /// 参照の参照まで辿った project を上流に数えること
    /// compile の記録の無い参照先を build されない project に残すこと
    /// 参照されない project を含めないこと
    /// ソースとそれ以外の入力を分けること
    /// </summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Projects_reached_through_references_are_upstream_and_uncompiled_ones_are_unbuilt()
    {
        var sut = Invocation("Calc") with
        {
            Arguments = [.. Invocation("Calc").Arguments, "/reference:Lib.dll"],
        };
        var test = Invocation("Calc.Tests");
        var library = Invocation("Library");
        var deep = Invocation("Deep");
        var native = Path.Combine(Root, "Native", "Native.vcxproj");
        var references = new Dictionary<string, IReadOnlySet<string>>
        {
            [test.ProjectFile] = new HashSet<string> { sut.ProjectFile, native },
            [sut.ProjectFile] = new HashSet<string> { library.ProjectFile },
            [library.ProjectFile] = new HashSet<string> { deep.ProjectFile },
            [deep.ProjectFile] = new HashSet<string> { sut.ProjectFile },
        };

        var graph = TargetGraphs.Build(
            sut,
            test,
            [sut, test, library, deep, Invocation("Unrelated")],
            references
        );

        await Assert
            .That(graph.Upstream.Select(project => project.ProjectFile).ToArray())
            .IsEquivalentTo([library.ProjectFile, deep.ProjectFile]);
        await Assert
            .That(graph.Upstream.Single(project => project.ProjectFile == deep.ProjectFile).Sources)
            .IsEquivalentTo([Path.Combine(Root, "Deep", "Deep.cs")]);
        await Assert.That(graph.UnbuiltProjects).IsEquivalentTo([native]);
        await Assert
            .That(graph.Target.Sources)
            .IsEquivalentTo([Path.Combine(Root, "Calc", "Calc.cs")]);
        await Assert
            .That(graph.Target.OtherInputs)
            .IsEquivalentTo([Path.Combine(Root, "Calc", "Lib.dll")]);
    }

    /// <summary>project の directory にある同名のソース一つを compile する csc の呼び出し</summary>
    /// <param name="name">project の名前</param>
    /// <returns>csc の呼び出し</returns>
    private static CscInvocation Invocation(string name) =>
        new(
            Path.Combine(Root, name, $"{name}.csproj"),
            ["/target:library", $"/out:obj/{name}.dll", $"{name}.cs"],
            Path.Combine(Root, name, "obj", $"{name}.dll")
        );
}
