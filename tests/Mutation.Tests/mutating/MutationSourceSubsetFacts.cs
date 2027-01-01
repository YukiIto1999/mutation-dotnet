using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>変更行の部分集合を使う場合に変わったソースを持たない対象を build から外す準備の検査</summary>
public sealed class MutationSourceSubsetFacts
{
    /// <summary>変更行の部分集合を使う場合に変わったソースを持たない対象を build せず build しなかった理由と未分析の関係を持たせること</summary>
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

    /// <summary>build と評価と差分だけを置き換えた二つの対象の入力</summary>
    /// <remarks>変わっているのは一方の対象の production ともう一方の対象のテストだけ</remarks>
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
}
