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

    /// <summary>参照 DLL のファイル名だけが大文字小文字で異なるときの対象の識別</summary>
    [Test]
    public async Task A_reference_to_a_case_variant_is_not_evidence_for_a_different_binary()
    {
        var sut = SutCompilation("net10.0");
        var other = sut with { TargetRefPath = Path.ChangeExtension(sut.TargetRefPath!, ".DLL") };
        var test = TestCompilation("net10.0", other);
        var selected = TargetSelection.Select([sut, test], Frameworks(["net10.0"], ["net10.0"]), Projects(null));

        if (OperatingSystem.IsWindows())
        {
            await Assert.That(selected.IsFailed(out _, out var pair)).IsFalse();
            await Assert.That(pair!.Sut).IsEqualTo(sut);
        }
        else
        {
            await Assert.That(selected.IsFailed(out var failure, out _)
                && failure.Failure is PipelineFailure.CompilationUnresolved { ProjectPath: var path } && path == Sut).IsTrue();
        }
    }
}
