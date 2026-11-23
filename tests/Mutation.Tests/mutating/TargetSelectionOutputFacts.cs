using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class TargetSelectionFacts
{
    /// <summary>別の framework が同じ実行時出力を上書きする場合の取り違えの拒否</summary>
    [Test]
    public async Task Different_frameworks_cannot_share_the_test_binary_path()
    {
        var sut9 = SutCompilation("net9.0");
        var sut10 = SutCompilation("net10.0");
        var test9 = TestCompilation("net9.0", sut9);
        var test10 = TestCompilation("net10.0", sut10, targetPath: test9.TargetPath);

        var selected = TargetSelection.Select(
            [sut9, test9, sut10, test10],
            Frameworks(["net9.0", "net10.0"], ["net9.0", "net10.0"]),
            Projects("net9.0")
        );

        await Assert.That(selected.IsFailed(out var failed, out _)
            && failed.Failure is PipelineFailure.CompilationUnresolved { ProjectPath: var path }
            && path == Tests).IsTrue();
    }

}
