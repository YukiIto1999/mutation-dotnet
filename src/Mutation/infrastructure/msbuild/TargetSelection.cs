using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>対象一件に使う、テスト project と対象 project の compile の組</summary>
/// <param name="Sut">テストの compile が参照する対象 project の compile</param>
/// <param name="Test">選んだ target framework のテスト project の compile</param>
/// <param name="TestAssembly">テストの compile の評価が示す、実行するテスト assembly の絶対 path</param>
public sealed record SelectedCompilations(RecordedCompilation Sut, RecordedCompilation Test, string TestAssembly);

/// <summary>binlog の compile の記録からの、対象一件に使う compile の選択</summary>
/// <remarks>
/// project の file 名や記録の順序で一つを選ばない。テスト project は target framework で選び、対象 project はテストの compile が参照した出力で選ぶ
/// 一つに決められない記録は失敗にする。compile が記録されていないだけの不足は、増分 build で省かれた可能性があるので CompilerArgumentsNotFound にする
/// </remarks>
public static class TargetSelection
{
    /// <summary>対象の指定に合う、テスト project と対象 project の compile の選択</summary>
    /// <param name="compilations">binlog に記録された評価ごとの compile</param>
    /// <param name="frameworks">project の絶対 path ごとの、build が評価した target framework の集合</param>
    /// <param name="projects">対象とテストの project の特定</param>
    /// <returns>成功なら選んだ compile の組とテスト assembly、失敗なら一つに決められなかった理由</returns>
    public static Result<SelectedCompilations, PipelineFailure> Select(
        IReadOnlyList<RecordedCompilation> compilations,
        IReadOnlyDictionary<string, IReadOnlySet<string>> frameworks,
        TargetProjects projects
    )
    {
        var testPath = Path.GetFullPath(projects.TestProjectPath);
        var framework = TestFramework(frameworks, testPath, projects.TargetFramework);
        if (framework.IsFailed(out var frameworkFailure, out var testFramework))
        {
            return frameworkFailure;
        }

        var test = Single(
            testPath,
            testFramework,
            compilations.Where(c =>
                SameFile(c.Invocation.ProjectFile, testPath)
                && string.Equals(c.TargetFramework, testFramework, StringComparison.OrdinalIgnoreCase)
            )
        );
        if (test.IsFailed(out var testFailure, out var testCompilation))
        {
            return testFailure;
        }

        if (testCompilation.TargetPath is not { } testAssembly)
        {
            return Result.Failed<PipelineFailure>(
                new PipelineFailure.CompilationUnresolved(
                    testPath,
                    $"{testFramework} の評価に TargetPath の記録がなく、実行するテスト assembly を決められない"
                )
            );
        }

        if (compilations.Any(c => SameFile(c.TargetPath, testAssembly) && !Equivalent(c, testCompilation)))
        {
            return Result.Failed<PipelineFailure>(
                new PipelineFailure.CompilationUnresolved(testPath, $"複数の compile が同じ TargetPath に書き出す: {testAssembly}")
            );
        }

        var sut = Sut(compilations, frameworks, Path.GetFullPath(projects.ProjectPath), testCompilation);
        if (sut.IsFailed(out var sutFailure, out var sutCompilation))
        {
            return sutFailure;
        }

        return Result.Succeeded(new SelectedCompilations(sutCompilation, testCompilation, testAssembly));
    }

    /// <summary>テスト project の target framework の決定。指定があればそれを build が評価したか、なければ評価が一つだけか</summary>
    private static Result<string, PipelineFailure> TestFramework(
        IReadOnlyDictionary<string, IReadOnlySet<string>> frameworks,
        string testPath,
        string? requested
    )
    {
        string[] built = frameworks.TryGetValue(testPath, out var declared)
            ? [.. declared.Order(StringComparer.OrdinalIgnoreCase)]
            : [];
        if (requested is not null)
        {
            var match = Array.Find(built, f => string.Equals(f, requested, StringComparison.OrdinalIgnoreCase));
            return match is null
                ? Result.Failed<PipelineFailure>(new PipelineFailure.TargetFrameworkUnresolved(testPath, requested, built))
                : Result.Succeeded(match);
        }

        return built.Length == 1
            ? Result.Succeeded(built[0])
            : Result.Failed<PipelineFailure>(new PipelineFailure.TargetFrameworkUnresolved(testPath, null, built));
    }

    /// <summary>テストの compile が参照した出力を持つ、対象 project の compile の選択。テスト自身が対象ならその compile</summary>
    private static Result<RecordedCompilation, PipelineFailure> Sut(
        IReadOnlyList<RecordedCompilation> compilations,
        IReadOnlyDictionary<string, IReadOnlySet<string>> frameworks,
        string sutPath,
        RecordedCompilation test
    )
    {
        if (SameFile(sutPath, test.Invocation.ProjectFile))
        {
            return Result.Succeeded(test);
        }

        var all = compilations.Where(c => SameFile(c.Invocation.ProjectFile, sutPath)).ToArray();
        var references = References(test.Invocation);
        var referenced = all.Where(c => Outputs(c).Any(references.Contains)).ToArray();
        if (referenced.Length > 0 || !CompiledEveryFramework(frameworks, sutPath, all))
        {
            return Single(sutPath, $"{test.TargetFramework} のテストが参照する出力", referenced);
        }

        return Result.Failed<PipelineFailure>(
            new PipelineFailure.CompilationUnresolved(
                sutPath,
                $"{test.Invocation.ProjectFile} の {test.TargetFramework} の compile が、この project のどの target framework の出力も参照していない"
            )
        );
    }

    /// <summary>build が評価した対象 project の全 target framework に compile の記録があるか。あれば参照が無いことは増分 build の省略で説明できない</summary>
    private static bool CompiledEveryFramework(
        IReadOnlyDictionary<string, IReadOnlySet<string>> frameworks,
        string projectPath,
        RecordedCompilation[] compiled
    )
    {
        if (!frameworks.TryGetValue(projectPath, out var declared) || declared.Count == 0)
        {
            return false;
        }

        var recorded = compiled.Select(c => c.TargetFramework).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return declared.All(recorded.Contains);
    }

    /// <summary>候補の compile がただ一つか。同じ引数と出力の重複は一つに数える</summary>
    /// <param name="projectPath">候補の project の絶対 path</param>
    /// <param name="scope">失敗の説明に添える、候補を絞った条件</param>
    /// <param name="candidates">候補の compile</param>
    private static Result<RecordedCompilation, PipelineFailure> Single(
        string projectPath,
        string scope,
        IEnumerable<RecordedCompilation> candidates
    )
    {
        var distinct = candidates.Distinct(CompilationComparer.Instance).ToArray();
        return distinct.Length switch
        {
            0 => Result.Failed<PipelineFailure>(new PipelineFailure.CompilerArgumentsNotFound(projectPath)),
            1 => Result.Succeeded(distinct[0]),
            _ => Result.Failed<PipelineFailure>(
                new PipelineFailure.CompilationUnresolved(
                    projectPath,
                    $"{scope} の compile が {distinct.Length} 通り記録されている: {string.Join(", ", distinct.Select(c => c.Invocation.OutputPath))}"
                )
            ),
        };
    }

    /// <summary>project と評価と出力と引数による同じ compile 記録の識別</summary>
    private static bool Equivalent(RecordedCompilation left, RecordedCompilation right) =>
        ReferenceEquals(left, right)
        || (SameFile(left.Invocation.ProjectFile, right.Invocation.ProjectFile)
            && string.Equals(left.TargetFramework, right.TargetFramework, StringComparison.OrdinalIgnoreCase)
            && left.TestRunner == right.TestRunner
            && SameFile(left.TargetPath, right.TargetPath)
            && SameFile(left.TargetRefPath, right.TargetRefPath)
            && SameFile(left.Invocation.OutputPath, right.Invocation.OutputPath)
            && left.Invocation.Arguments.SequenceEqual(right.Invocation.Arguments, StringComparer.Ordinal));

    /// <summary>compile の出力として参照されうる path。実行時の出力、参照 assembly、csc の /out</summary>
    private static IEnumerable<string> Outputs(RecordedCompilation compilation)
    {
        if (compilation.TargetPath is { } targetPath)
        {
            yield return targetPath;
        }

        if (compilation.TargetRefPath is { } refPath)
        {
            yield return refPath;
        }

        yield return compilation.Invocation.OutputPath;
    }

    /// <summary>csc 呼び出しが参照する metadata の絶対 path の集合</summary>
    private static HashSet<string> References(CscInvocation invocation)
    {
        var baseDirectory = Path.GetDirectoryName(invocation.ProjectFile) ?? ".";
        var parsed = CSharpCommandLineParser.Default.Parse(invocation.Arguments, baseDirectory, sdkDirectory: null);
        return parsed
            .MetadataReferences.Select(reference => Path.GetFullPath(reference.Reference, baseDirectory))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>OS の大文字小文字の扱いを使う絶対 path の比較</summary>
    private static bool SameFile(string? left, string? right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>同一の compiler 記録の照合</summary>
    private sealed class CompilationComparer : IEqualityComparer<RecordedCompilation>
    {
        /// <summary>compiler 記録の比較器</summary>
        public static readonly CompilationComparer Instance = new();

        /// <inheritdoc />
        public bool Equals(RecordedCompilation? x, RecordedCompilation? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && Equivalent(x, y));

        /// <inheritdoc />
        public int GetHashCode(RecordedCompilation obj) =>
            (OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .GetHashCode(obj.Invocation.OutputPath);
    }
}
