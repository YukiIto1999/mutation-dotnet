using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>binlog の compile の記録から、テスト project の target framework と、テストが参照した対象の compile を選ぶことの検査</summary>
public sealed partial class TargetSelectionFacts
{
    /// <summary>fixture の project を置く root</summary>
    private static readonly string Root = Path.GetFullPath("target-selection");

    /// <summary>変異対象 project</summary>
    private static readonly string Sut = Path.Combine(Root, "Calc", "Calc.csproj");

    /// <summary>テスト project</summary>
    private static readonly string Tests = Path.Combine(Root, "Calc.Tests", "Calc.Tests.csproj");

    /// <summary>一つの target framework だけを持つテスト project では、指定がなくてもその compile を選び、テスト assembly は評価の TargetPath であること</summary>
    [Test]
    public async Task A_single_framework_needs_no_selection_and_runs_the_evaluated_target_path()
    {
        var sut = SutCompilation("net10.0");
        var test = TestCompilation("net10.0", sut, targetPath: Path.Combine(Root, "artifacts", "bin", "Calc.Tests", "Calc.Tests.dll"));

        var selected = TargetSelection.Select([sut, test], Frameworks(["net10.0"], ["net10.0"]), Projects(null));

        await Assert.That(selected.IsFailed(out _, out var pair)).IsFalse();
        await Assert.That(pair!.Test).IsEqualTo(test);
        await Assert.That(pair.Sut).IsEqualTo(sut);
        await Assert.That(pair.TestAssembly).IsEqualTo(Path.Combine(Root, "artifacts", "bin", "Calc.Tests", "Calc.Tests.dll"));
    }

    /// <summary>複数の target framework を持つテスト project を、指定なしで最初や最後の記録に決めず、build が評価した全てを添えて失敗にすること</summary>
    [Test]
    public async Task Several_frameworks_without_a_selection_are_rejected_with_the_built_frameworks()
    {
        var sut9 = SutCompilation("net9.0");
        var sut10 = SutCompilation("net10.0");
        var compilations = new[] { sut9, sut10, TestCompilation("net9.0", sut9), TestCompilation("net10.0", sut10) };

        var selected = TargetSelection.Select(compilations, Frameworks(["net9.0", "net10.0"], ["net9.0", "net10.0"]), Projects(null));

        await Assert.That(selected.IsFailed(out var failed, out _)).IsTrue();
        await Assert.That(failed.Failure is PipelineFailure.TargetFrameworkUnresolved { Requested: null } unresolved
            && unresolved.TestProjectPath == Tests
            && unresolved.Built.SequenceEqual(["net10.0", "net9.0"])).IsTrue();
    }

    /// <summary>指定した target framework のテストの compile と、それが参照した対象の compile を、記録の順によらず選ぶこと</summary>
    /// <param name="framework">選ぶ target framework</param>
    [Test]
    [Arguments("net9.0")]
    [Arguments("net10.0")]
    [Arguments("NET9.0")]
    public async Task The_selected_framework_pairs_the_test_with_the_sut_output_it_referenced(string framework)
    {
        var sut9 = SutCompilation("net9.0");
        var sut10 = SutCompilation("net10.0");
        var test9 = TestCompilation("net9.0", sut9);
        var test10 = TestCompilation("net10.0", sut10);

        var selected = TargetSelection.Select(
            [test10, sut10, test9, sut9],
            Frameworks(["net9.0", "net10.0"], ["net9.0", "net10.0"]),
            Projects(framework)
        );

        (RecordedCompilation Sut, RecordedCompilation Test) expected =
            framework.Equals("net10.0", StringComparison.Ordinal) ? (sut10, test10) : (sut9, test9);
        await Assert.That(selected.IsFailed(out _, out var pair)).IsFalse();
        await Assert.That(pair!.Sut).IsEqualTo(expected.Sut);
        await Assert.That(pair.Test).IsEqualTo(expected.Test);
        await Assert.That(pair.TestAssembly).IsEqualTo(expected.Test.TargetPath);
    }

    /// <summary>対象の target framework がテストと違っても、テストが参照した参照 assembly から対象の compile を選ぶこと</summary>
    [Test]
    public async Task A_sut_with_a_different_framework_is_found_by_the_reference_of_the_test()
    {
        var sutStandard = SutCompilation("netstandard2.0");
        var sut10 = SutCompilation("net10.0");
        var test = TestCompilation("net9.0", sutStandard);

        var selected = TargetSelection.Select(
            [sut10, sutStandard, test],
            Frameworks(["netstandard2.0", "net10.0"], ["net9.0"]),
            Projects(null)
        );

        await Assert.That(selected.IsFailed(out _, out var pair)).IsFalse();
        await Assert.That(pair!.Sut).IsEqualTo(sutStandard);
    }

    /// <summary>build が評価していない target framework の指定を、評価した target framework を添えて失敗にすること</summary>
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
        await Assert.That(failed.Failure is PipelineFailure.TargetFrameworkUnresolved { Requested: "net8.0" } unresolved
            && unresolved.Built.SequenceEqual(["net10.0"])).IsTrue();
    }

    /// <summary>評価を読み取れなかったテスト project を、一つの target framework と見なさずに失敗にすること</summary>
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
        await Assert.That(failed.Failure is PipelineFailure.TargetFrameworkUnresolved { Built.Count: 0 }).IsTrue();
    }

    /// <summary>選んだ target framework のテストか、それが参照した対象の compile が記録に無ければ、増分 build の省略として再 build で補える失敗にすること</summary>
    [Test]
    public async Task A_missing_compile_of_the_selected_framework_is_reported_as_not_found()
    {
        var sut9 = SutCompilation("net9.0");
        var sut10 = SutCompilation("net10.0");
        var frameworks = Frameworks(["net9.0", "net10.0"], ["net9.0", "net10.0"]);

        var noTest = TargetSelection.Select([sut9, sut10, TestCompilation("net10.0", sut10)], frameworks, Projects("net9.0"));
        var noSut = TargetSelection.Select([sut10, TestCompilation("net9.0", sut9)], frameworks, Projects("net9.0"));

        await Assert.That(noTest.IsFailed(out var testFailure, out _)
            && testFailure.Failure is PipelineFailure.CompilerArgumentsNotFound { ProjectPath: var testPath }
            && testPath == Tests).IsTrue();
        await Assert.That(noSut.IsFailed(out var sutFailure, out _)
            && sutFailure.Failure is PipelineFailure.CompilerArgumentsNotFound { ProjectPath: var sutPath }
            && sutPath == Sut).IsTrue();
    }

    /// <summary>対象の全 target framework の compile が記録されていても、テストがどれも参照していなければ、再 build で補えない失敗にすること</summary>
    [Test]
    public async Task A_test_that_references_no_output_of_the_sut_is_unresolved()
    {
        var sut = SutCompilation("net10.0");
        var unrelated = SutCompilation("net9.0");
        var test = TestCompilation("net10.0", unrelated);

        var selected = TargetSelection.Select([sut, test], Frameworks(["net10.0"], ["net10.0"]), Projects(null));

        await Assert.That(selected.IsFailed(out var failed, out _)
            && failed.Failure is PipelineFailure.CompilationUnresolved { ProjectPath: var path }
            && path == Sut).IsTrue();
    }

    /// <summary>同じ target framework のテストの compile が別の出力で二通り記録されていれば、どちらかに決めず失敗にすること</summary>
    [Test]
    public async Task Two_distinct_compiles_of_one_framework_are_unresolved()
    {
        var sut = SutCompilation("net10.0");
        var first = TestCompilation("net10.0", sut);
        var second = first with
        {
            Invocation = new CscInvocation(Tests, [.. first.Invocation.Arguments, "/define:OTHER"], Path.Combine(Root, "other", "Calc.Tests.dll")),
        };

        var selected = TargetSelection.Select([sut, first, second], Frameworks(["net10.0"], ["net10.0"]), Projects(null));

        await Assert.That(selected.IsFailed(out var failed, out _)
            && failed.Failure is PipelineFailure.CompilationUnresolved { ProjectPath: var path }
            && path == Tests).IsTrue();
    }

    /// <summary>引数と出力が同じ compile の重複は一つに数えること</summary>
    [Test]
    public async Task Identical_duplicate_records_count_as_one_compile()
    {
        var sut = SutCompilation("net10.0");
        var test = TestCompilation("net10.0", sut);
        var duplicate = test with { Invocation = test.Invocation with { Arguments = [.. test.Invocation.Arguments] } };

        var selected = TargetSelection.Select([sut, test, duplicate], Frameworks(["net10.0"], ["net10.0"]), Projects(null));

        await Assert.That(selected.IsFailed(out _, out _)).IsFalse();
    }

    /// <summary>評価に TargetPath の記録が無いテストを、obj の出力から bin を推測せずに失敗にすること</summary>
    [Test]
    public async Task A_test_compile_without_a_target_path_is_unresolved()
    {
        var sut = SutCompilation("net10.0");
        var test = TestCompilation("net10.0", sut) with { TargetPath = null };

        var selected = TargetSelection.Select([sut, test], Frameworks(["net10.0"], ["net10.0"]), Projects(null));

        await Assert.That(selected.IsFailed(out var failed, out _)
            && failed.Failure is PipelineFailure.CompilationUnresolved { ProjectPath: var path }
            && path == Tests).IsTrue();
    }

    /// <summary>テスト project 自身が対象なら、選んだテストの compile をそのまま対象の compile にすること</summary>
    [Test]
    public async Task A_test_project_that_is_its_own_target_uses_the_selected_compile()
    {
        var test = TestCompilation("net10.0", SutCompilation("net9.0"));

        var selected = TargetSelection.Select(
            [test],
            Frameworks([], ["net10.0"]),
            new TargetProjects(Tests, Tests, "Debug")
        );

        await Assert.That(selected.IsFailed(out _, out var pair)).IsFalse();
        await Assert.That(pair!.Sut).IsEqualTo(test);
    }

    /// <summary>target framework を指定できる対象の特定</summary>
    private static TargetProjects Projects(string? framework) => new(Sut, Tests, "Debug", framework);

    /// <summary>対象とテストの project が評価した target framework の表</summary>
    private static Dictionary<string, IReadOnlySet<string>> Frameworks(string[] sut, string[] test)
    {
        var frameworks = new Dictionary<string, IReadOnlySet<string>>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            [Tests] = test.ToHashSet(StringComparer.OrdinalIgnoreCase),
        };
        if (sut.Length > 0)
        {
            frameworks[Sut] = sut.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        return frameworks;
    }

    /// <summary>target framework ごとの出力と参照 assembly を持つ、対象 project の compile</summary>
    private static RecordedCompilation SutCompilation(string framework)
    {
        var output = Path.Combine(Root, "Calc", "obj", "Debug", framework, "Calc.dll");
        return new RecordedCompilation(
            new CscInvocation(Sut, ["/target:library", $"/out:{output}", $"/define:{framework.ToUpperInvariant()}"], output),
            framework,
            Path.Combine(Root, "Calc", "bin", "Debug", framework, "Calc.dll"),
            Path.Combine(Root, "Calc", "obj", "Debug", framework, "ref", "Calc.dll")
        );
    }

    /// <summary>対象の compile の参照 assembly を参照する、テスト project の compile</summary>
    private static RecordedCompilation TestCompilation(string framework, RecordedCompilation sut, string? targetPath = null)
    {
        var output = Path.Combine(Root, "Calc.Tests", "obj", "Debug", framework, "Calc.Tests.dll");
        return new RecordedCompilation(
            new CscInvocation(Tests, ["/target:library", $"/out:{output}", $"/reference:{sut.TargetRefPath}"], output),
            framework,
            targetPath ?? Path.Combine(Root, "Calc.Tests", "bin", "Debug", framework, "Calc.Tests.dll"),
            null
        );
    }
}
