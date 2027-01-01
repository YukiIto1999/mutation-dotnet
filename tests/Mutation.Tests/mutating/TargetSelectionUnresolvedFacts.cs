using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class TargetSelectionFacts
{
    /// <summary>複数の target framework を持つテスト project を指定なしで最初や最後の記録に決めずに build が評価した全てを添えて失敗にすること</summary>
    [Test]
    public async Task Several_frameworks_without_a_selection_are_rejected_with_the_built_frameworks()
    {
        var sut9 = SutCompilation("net9.0");
        var sut10 = SutCompilation("net10.0");
        var compilations = new[]
        {
            sut9,
            sut10,
            TestCompilation("net9.0", sut9),
            TestCompilation("net10.0", sut10),
        };

        var selected = TargetSelection.Select(
            compilations,
            Frameworks(["net9.0", "net10.0"], ["net9.0", "net10.0"]),
            Projects(null)
        );

        await Assert.That(selected.IsFailed(out var failed, out _)).IsTrue();
        await Assert
            .That(
                failed.Failure
                    is PipelineFailure.TargetFrameworkUnresolved { Requested: null } unresolved
                    && unresolved.TestProjectPath == Tests
                    && unresolved.Built.SequenceEqual(["net10.0", "net9.0"])
            )
            .IsTrue();
    }

    /// <summary>build が評価していない target framework が指定された場合に評価した target framework を添えて失敗にすること</summary>
    [Test]
    public async Task A_framework_the_build_did_not_evaluate_is_rejected()
    {
        var sut = SutCompilation("net10.0");

        var selected = TargetSelection.Select(
            [sut, TestCompilation("net10.0", sut)],
            Frameworks(["net10.0"], ["net10.0"]),
            Projects("net8.0")
        );

        await Assert.That(selected.IsFailed(out var failed, out _)).IsTrue();
        await Assert
            .That(
                failed.Failure
                    is PipelineFailure.TargetFrameworkUnresolved { Requested: "net8.0" } unresolved
                    && unresolved.Built.SequenceEqual(["net10.0"])
            )
            .IsTrue();
    }

    /// <summary>評価を読み取れなかったテスト project を一つの target framework と見なさずに失敗にすること</summary>
    [Test]
    public async Task A_test_project_without_evaluated_frameworks_is_rejected()
    {
        var sut = SutCompilation("net10.0");

        var selected = TargetSelection.Select(
            [sut, TestCompilation("net10.0", sut)],
            new Dictionary<string, IReadOnlySet<string>>(),
            Projects(null)
        );

        await Assert.That(selected.IsFailed(out var failed, out _)).IsTrue();
        await Assert
            .That(failed.Failure is PipelineFailure.TargetFrameworkUnresolved { Built.Count: 0 })
            .IsTrue();
    }

    /// <summary>選んだ target framework のテストの compile か対象 project の compile が記録に一つも無ければその project を build していない失敗にすること</summary>
    [Test]
    public async Task A_project_without_any_compile_is_reported_as_not_built()
    {
        var sut9 = SutCompilation("net9.0");
        var sut10 = SutCompilation("net10.0");
        var frameworks = Frameworks(["net9.0", "net10.0"], ["net9.0", "net10.0"]);

        var noTest = TargetSelection.Select(
            [sut9, sut10, TestCompilation("net10.0", sut10)],
            frameworks,
            Projects("net9.0")
        );
        var noSut = TargetSelection.Select(
            [TestCompilation("net9.0", sut9)],
            frameworks,
            Projects("net9.0")
        );

        await Assert
            .That(
                noTest.IsFailed(out var testFailure, out _)
                    && testFailure.Failure
                        is PipelineFailure.CompilerArgumentsNotFound { ProjectPath: var testPath }
                    && testPath == Tests
            )
            .IsTrue();
        await Assert
            .That(
                noSut.IsFailed(out var sutFailure, out _)
                    && sutFailure.Failure
                        is PipelineFailure.CompilerArgumentsNotFound { ProjectPath: var sutPath }
                    && sutPath == Sut
            )
            .IsTrue();
    }

    /// <summary>対象を compile した記録があってもテストがその出力を参照していなければ build していない失敗と区別して一つに決められない失敗にすること</summary>
    [Test]
    public async Task A_test_that_references_no_output_of_the_sut_is_unresolved()
    {
        var sut = SutCompilation("net10.0");
        var unrelated = SutCompilation("net9.0");
        var test = TestCompilation("net10.0", unrelated);

        var selected = TargetSelection.Select(
            [sut, test],
            Frameworks(["net9.0", "net10.0"], ["net10.0"]),
            Projects(null)
        );

        await Assert
            .That(
                selected.IsFailed(out var failed, out _)
                    && failed.Failure
                        is PipelineFailure.CompilationUnresolved { ProjectPath: var path }
                    && path == Sut
            )
            .IsTrue();
    }

    /// <summary>評価に TargetPath の記録が無いテストを obj の出力から bin を推測せずに失敗にすること</summary>
    [Test]
    public async Task A_test_compile_without_a_target_path_is_unresolved()
    {
        var sut = SutCompilation("net10.0");
        var test = TestCompilation("net10.0", sut) with { TargetPath = null };

        var selected = TargetSelection.Select(
            [sut, test],
            Frameworks(["net10.0"], ["net10.0"]),
            Projects(null)
        );

        await Assert
            .That(
                selected.IsFailed(out var failed, out _)
                    && failed.Failure
                        is PipelineFailure.CompilationUnresolved { ProjectPath: var path }
                    && path == Tests
            )
            .IsTrue();
    }
}
