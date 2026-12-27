using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure;
using Mutation.Infrastructure.Git;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>同じ project の準備を重ねたときの生成入力の隔離</summary>
public sealed class MutationSourceFacts
{
    /// <summary>後の準備で演算子を除外しても、先に準備した対象の算術変異が失われないこと</summary>
    [Test]
    public async Task Preparing_the_same_project_again_does_not_replace_an_earlier_targets_selection()
    {
        using var fixture = new PreparedProjectFixture();
        var source = new MutationSource(
            new PrepareTarget(fixture, fixture),
            new GenerateMutants(new MutationCompilation(), new ChangedLinesFromGit()),
            new Fingerprints(),
            fixture
        );
        var selection = new MutationSelection([], null, false, [], []);
        var execution = new ExecutionSettings(1, false, false, false);
        var host = new WorkerHost("/missing/dotnet", "/missing/worker.dll");
        var first = await source.PrepareAsync(
            [fixture.Projects],
            new RunLayout(fixture.Root, selection),
            execution,
            host
        );
        var later = await source.PrepareAsync(
            [fixture.Projects],
            new RunLayout(
                fixture.Root,
                selection with
                {
                    IgnoredOperators = ["BinaryOperatorMutator"],
                }
            ),
            execution,
            host
        );
        await Assert.That(later.IsFailed(out _, out _)).IsFalse();
        await Assert.That(first.IsFailed(out _, out var prepared)).IsFalse();
        if (prepared!.Single().IsFailed(out var failure, out var target))
        {
            throw new InvalidOperationException(failure.Failure.ToString());
        }

        var generated = await target.GenerateAsync(
            Path.Combine(fixture.Root, "mutated"),
            CancellationToken.None
        );

        await Assert.That(generated.IsFailed(out _, out var artifact)).IsFalse();
        await Assert
            .That(artifact!.Mutants.Any(mutant => mutant.OperatorName == "BinaryOperatorMutator"))
            .IsTrue();
    }

    /// <summary>変更行の部分集合で、変わったソースを持たない対象を build せず、build しなかった理由と未分析の関係を持たせること</summary>
    [Test]
    public async Task A_target_without_a_changed_source_is_left_out_of_the_build_and_keeps_its_unanalysed_relations()
    {
        var fixture = new TwoTargetFixture();
        var source = new MutationSource(
            new PrepareTarget(fixture, fixture),
            new GenerateMutants(new MutationCompilation(), fixture),
            new Fingerprints(),
            fixture
        );
        var selection = new MutationSelection([], "base", true, [], []);
        var execution = new ExecutionSettings(1, false, false, false);
        var host = new WorkerHost("/missing/dotnet", "/missing/worker.dll");

        var prepared = await source.PrepareAsync(
            [fixture.Changed, fixture.Untouched],
            new RunLayout("/missing/output", selection),
            execution,
            host
        );

        await Assert.That(prepared.IsFailed(out _, out var targets)).IsFalse();
        await Assert.That(fixture.Built).IsEquivalentTo([fixture.Changed.TestProjectPath]);
        await Assert.That(targets![0].IsFailed(out _, out var changed)).IsFalse();
        await Assert.That(changed!.Unbuilt).IsNull();
        await Assert.That(targets[1].IsFailed(out _, out var untouched)).IsFalse();
        await Assert.That(untouched!.Unbuilt is UnbuiltReason.NoChangedSource).IsTrue();
        await Assert.That(untouched.Selection!.Scope is SelectionScope.ExplicitSubset).IsTrue();
        await Assert
            .That(untouched.Selection.Unanalysed.Select(reason => reason.Relation.Name).ToArray())
            .IsEquivalentTo(["test-changed", "unknown-input"]);
    }

    /// <summary>build と評価と差分だけを置き換えた、二つの対象の入力</summary>
    /// <remarks>一方の対象の production と、もう一方の対象のテストだけが変わっている</remarks>
    private sealed class TwoTargetFixture
        : IBinlogBuilds,
            ILocateTargets,
            IProjectEvaluations,
            IChangedLines
    {
        /// <summary>production の変わった対象</summary>
        public TargetProjects Changed { get; } =
            new(
                Path.GetFullPath("/repo/A/A.csproj"),
                Path.GetFullPath("/repo/A.Tests/A.Tests.csproj"),
                "Debug"
            );

        /// <summary>テストだけが変わった対象</summary>
        public TargetProjects Untouched { get; } =
            new(
                Path.GetFullPath("/repo/B/B.csproj"),
                Path.GetFullPath("/repo/B.Tests/B.Tests.csproj"),
                "Debug"
            );

        /// <summary>build に渡したテスト project</summary>
        public List<string> Built { get; } = [];

        /// <summary>評価が示す Compile item</summary>
        private Dictionary<string, string[]> Items =>
            new(StringComparer.Ordinal)
            {
                [Changed.ProjectPath] = [Path.GetFullPath("/repo/A/A.cs")],
                [Changed.TestProjectPath] = [Path.GetFullPath("/repo/A.Tests/ATests.cs")],
                [Untouched.ProjectPath] = [Path.GetFullPath("/repo/B/B.cs")],
                [Untouched.TestProjectPath] = [Path.GetFullPath("/repo/B.Tests/BTests.cs")],
            };

        /// <inheritdoc />
        public Task<IReadOnlyList<IReadOnlyList<string>?>> CompileItemsAsync(
            IReadOnlyList<string> projects,
            string configuration,
            CancellationToken cancellation
        ) =>
            Task.FromResult<IReadOnlyList<IReadOnlyList<string>?>>([
                .. projects.Select(project => (IReadOnlyList<string>?)Items[project]),
            ]);

        /// <inheritdoc />
        public Result<ChangedLines, PipelineFailure> Resolve(string directory, string sinceRef) =>
            Result.Succeeded(
                new ChangedLines(
                    new Dictionary<string, IReadOnlyList<LineRange>>(StringComparer.Ordinal)
                    {
                        [Path.GetFullPath("/repo/A/A.cs")] = [new LineRange(1, 1)],
                        [Path.GetFullPath("/repo/B.Tests/BTests.cs")] = [new LineRange(1, 1)],
                    }
                )
            );

        /// <inheritdoc />
        public Task<Result<string, PipelineFailure>> BuildAsync(
            IReadOnlyList<TargetProjects> projects,
            string workDirectory,
            CancellationToken cancellation
        )
        {
            Built.AddRange(projects.Select(project => project.TestProjectPath));
            return Task.FromResult<Result<string, PipelineFailure>>(
                Result.Succeeded("prepared.binlog")
            );
        }

        /// <inheritdoc />
        public Result<
            IReadOnlyList<Result<LocatedTarget, PipelineFailure>>,
            PipelineFailure
        > Locate(string binlogPath, IReadOnlyList<TargetProjects> projects) =>
            Result.Succeeded<IReadOnlyList<Result<LocatedTarget, PipelineFailure>>>([
                .. projects.Select(Locate),
            ]);

        private Result<LocatedTarget, PipelineFailure> Locate(TargetProjects projects)
        {
            var file = Items[projects.ProjectPath][0];
            var output = Path.ChangeExtension(projects.ProjectPath, ".dll");
            return Result.Succeeded(
                new LocatedTarget(
                    new CscInvocation(
                        projects.ProjectPath,
                        ["/target:library", $"/out:{output}", file],
                        output
                    ),
                    Path.ChangeExtension(projects.TestProjectPath, ".dll"),
                    new TargetGraph(
                        new ProjectInputs(projects.ProjectPath, [file], []),
                        new ProjectInputs(
                            projects.TestProjectPath,
                            Items[projects.TestProjectPath],
                            []
                        ),
                        [],
                        []
                    )
                )
            );
        }
    }

    /// <summary>build の入出力だけを置き換え、生成は実際の Roslyn で行う一時 project</summary>
    private sealed class PreparedProjectFixture
        : IBinlogBuilds,
            ILocateTargets,
            IProjectEvaluations,
            IDisposable
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<IReadOnlyList<string>?>> CompileItemsAsync(
            IReadOnlyList<string> projects,
            string configuration,
            CancellationToken cancellation
        ) =>
            throw new InvalidOperationException(
                "変更行の部分集合も --mutate も指定しない走行は評価しない"
            );

        /// <summary>所有する一時 directory</summary>
        public string Root { get; } =
            Directory.CreateTempSubdirectory("mutation-prepared-input").FullName;

        /// <summary>同じ path で準備を重ねる対象</summary>
        public TargetProjects Projects =>
            new(Path.Combine(Root, "Fixture.csproj"), Path.Combine(Root, "Tests.csproj"), "Debug");

        /// <inheritdoc />
        public Task<Result<string, PipelineFailure>> BuildAsync(
            IReadOnlyList<TargetProjects> projects,
            string workDirectory,
            CancellationToken cancellation
        ) => Task.FromResult<Result<string, PipelineFailure>>(Result.Succeeded("prepared.binlog"));

        /// <inheritdoc />
        public Result<
            IReadOnlyList<Result<LocatedTarget, PipelineFailure>>,
            PipelineFailure
        > Locate(string binlogPath, IReadOnlyList<TargetProjects> projects) =>
            Result.Succeeded<IReadOnlyList<Result<LocatedTarget, PipelineFailure>>>([
                .. projects.Select(Locate),
            ]);

        private Result<LocatedTarget, PipelineFailure> Locate(TargetProjects projects)
        {
            var file = Path.Combine(Root, "Fixture.cs");
            File.WriteAllText(
                file,
                "public static class C { public static int Add(int left, int right) => left + right; }"
            );
            var output = Path.Combine(Root, "Fixture.dll");
            string[] arguments =
            [
                "/target:library",
                $"/out:{output}",
                $"/reference:{typeof(object).Assembly.Location}",
                file,
            ];
            return Result.Succeeded(
                new LocatedTarget(
                    new CscInvocation(projects.ProjectPath, arguments, output),
                    Path.Combine(Root, "Tests.dll"),
                    new TargetGraph(
                        new ProjectInputs(projects.ProjectPath, [file], []),
                        new ProjectInputs(projects.TestProjectPath, [], []),
                        [],
                        []
                    )
                )
            );
        }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
