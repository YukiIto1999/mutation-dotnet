using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>build の前に外した対象に関する再開記録の同一性と候補の範囲</summary>
public sealed class MutationSourceUnbuiltFacts
{
    /// <summary>変異を作らないと決まっていて変わった source を持たない対象</summary>
    private static readonly TargetProjects Target = new(
        Path.GetFullPath("/repo/B/B.csproj"),
        Path.GetFullPath("/repo/B.Tests/B.Tests.csproj"),
        "Debug"
    );

    /// <summary>対象の外の変わった文書</summary>
    private static readonly string Readme = Path.GetFullPath("/repo/README.md");

    /// <summary>対象の置き場の外の source</summary>
    private static readonly string Shared = Path.GetFullPath("/repo/docs/Shared.cs");

    /// <summary>外した対象の同一性は変わった file の集合と消えたかどうかで変わり差分の並びでは変わらないこと</summary>
    /// <remarks>再開記録は同一性で照合するので差分が変わったのに同一性が同じなら前の走行の続きを誤って受け入れるという問題</remarks>
    [Test]
    public async Task Identity_of_an_unbuilt_target_follows_the_changed_and_deleted_files()
    {
        var selection = new MutationSelection([], "base", true, [], []);
        var original = await Identity(selection, Changes([Readme, Shared], []));

        var reordered = await Identity(selection, Changes([Shared, Readme], []));
        var fewer = await Identity(selection, Changes([Readme], []));
        var deleted = await Identity(selection, Changes([Readme, Shared], [Shared]));

        await Assert.That(reordered).IsEqualTo(original);
        await Assert.That(fewer).IsNotEqualTo(original);
        await Assert.That(deleted).IsNotEqualTo(original);
    }

    /// <summary>`--mutate` の範囲の外の対象も `--since` の差分を解いて候補の範囲を記録し差分を解けなければ外した理由でなく差分の失敗を返すこと</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_target_outside_the_mutate_scope_still_resolves_the_diff_of_since(
        bool resolvable
    )
    {
        var failure = new PipelineFailure.SinceUnavailable("基点 base を解けない");
        var scene = new Scene(
            resolvable ? Changes([Readme], []) : Result.Failed<PipelineFailure>(failure)
        );

        PipelineFailure? expected = resolvable ? null : failure;

        var prepared = await scene.PrepareAsync(
            new MutationSelection(["Other.cs"], "base", false, [], [])
        );
        PipelineFailure? actual = prepared.IsFailed(out var failed, out var target)
            ? failed.Failure
            : null;

        await Assert.That(scene.Built).IsEqualTo(0);
        await Assert.That(actual).IsEqualTo(expected);
        await Assert
            .That(target?.Unbuilt is UnbuiltReason.OutsideMutateScope)
            .IsEqualTo(resolvable);
        await Assert.That(target?.Selection is not null).IsEqualTo(resolvable);
    }

    /// <summary>`--since` の基点を解けない対象は対象を外す判定を使わない走行でも build せずに差分の失敗を返すこと</summary>
    /// <param name="changedLinesOnly">変更行の部分集合だけを求めるか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_unresolvable_base_of_since_fails_before_the_build(bool changedLinesOnly)
    {
        var failure = new PipelineFailure.SinceUnavailable("基点 base を解けない");
        var scene = new Scene(Result.Failed<PipelineFailure>(failure));

        var prepared = await scene.PrepareAsync(
            new MutationSelection([], "base", changedLinesOnly, [], [])
        );
        PipelineFailure? actual = prepared.IsFailed(out var failed, out _) ? failed.Failure : null;

        await Assert.That(actual).IsEqualTo(failure);
        await Assert.That(scene.Built).IsEqualTo(0);
    }

    /// <summary>外した対象の同一性(決めた差分で準備)</summary>
    /// <param name="selection">変異候補を選ぶ指定</param>
    /// <param name="changes">差分の解決の結果</param>
    /// <returns>準備した対象の同一性</returns>
    private static async Task<ReuseIdentity> Identity(
        MutationSelection selection,
        Result<ChangedLines, PipelineFailure> changes
    )
    {
        var prepared = await new Scene(changes).PrepareAsync(selection);
        return prepared.IsFailed(out var failed, out var target)
            ? throw new InvalidOperationException(failed.Failure.ToString())
            : target.Identity.Verified();
    }

    /// <summary>変わった file と消えた file からの差分</summary>
    /// <param name="files">変わった file の絶対 path の並び</param>
    /// <param name="deleted">消えた file の絶対 path</param>
    /// <returns>並びの順に file を持つ差分</returns>
    private static Result<ChangedLines, PipelineFailure> Changes(
        IEnumerable<string> files,
        IEnumerable<string> deleted
    ) =>
        Result.Succeeded(
            new ChangedLines(
                files.ToDictionary(
                    file => file,
                    IReadOnlyList<LineRange> (_) => [new LineRange(1, 1)],
                    StringComparer.Ordinal
                ),
                deleted.ToHashSet(StringComparer.Ordinal)
            )
        );

    /// <summary>評価と差分を置き換えて build と指紋の計算を数えるだけの準備の入力</summary>
    /// <param name="changes">差分の解決の結果</param>
    private sealed class Scene(Result<ChangedLines, PipelineFailure> changes)
        : IBinlogBuilds,
            ILocateTargets,
            IProjectEvaluations,
            IChangedLines,
            IFingerprints
    {
        /// <summary>build を求められた回数</summary>
        public int Built { get; private set; }

        /// <summary>一件の対象の準備</summary>
        /// <param name="selection">変異候補を選ぶ指定</param>
        /// <returns>対象の準備の結果</returns>
        public async Task<Result<PreparedTarget, PipelineFailure>> PrepareAsync(
            MutationSelection selection
        )
        {
            var source = new MutationSource(
                new PrepareTarget(this, this),
                new GenerateMutants(new MutationCompilation(), this),
                this,
                this
            );
            var execution = new ExecutionSettings(1, false, false, false);
            var prepared = await source.PrepareAsync(
                [Target],
                new RunLayout("/missing/output", selection),
                execution,
                new WorkerHost("/missing/dotnet", "/missing/worker.dll")
            );
            return prepared.IsFailed(out var failed, out var targets)
                ? throw new InvalidOperationException(failed.Failure.ToString())
                : targets.Single();
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<IReadOnlyList<string>?>> CompileItemsAsync(
            IReadOnlyList<string> projects,
            string configuration,
            CancellationToken cancellation
        ) =>
            Task.FromResult<IReadOnlyList<IReadOnlyList<string>?>>([
                .. projects.Select(project =>
                    (IReadOnlyList<string>?)[Path.ChangeExtension(project, ".cs")]
                ),
            ]);

        /// <inheritdoc />
        public Result<ChangedLines, PipelineFailure> Resolve(string directory, string sinceRef) =>
            changes;

        /// <inheritdoc />
        public Task<Result<string, PipelineFailure>> BuildAsync(
            IReadOnlyList<TargetProjects> projects,
            string workDirectory,
            CancellationToken cancellation
        )
        {
            Built++;
            return Task.FromResult<Result<string, PipelineFailure>>(
                Result.Failed<PipelineFailure>(
                    new PipelineFailure.BuildFailed("外した対象を build した")
                )
            );
        }

        /// <inheritdoc />
        public Result<
            IReadOnlyList<Result<LocatedTarget, PipelineFailure>>,
            PipelineFailure
        > Locate(string binlogPath, IReadOnlyList<TargetProjects> projects) =>
            throw new InvalidOperationException("外した対象の binlog は読まない");

        /// <inheritdoc />
        public Result<RunClosure, UnverifiedInput> Capture(
            ReuseSettings settings,
            string outputDirectory,
            WorkerHost worker
        ) => Result.Failed(UnverifiedInputs.Unreadable);

        /// <inheritdoc />
        public TargetInputs Observe(
            Result<RunClosure, UnverifiedInput> run,
            CscInvocation invocation,
            TargetGraph graph,
            string testAssemblyPath,
            ChangedLines? changes,
            string selection
        ) => throw new InvalidOperationException("外した対象の同一性は build の入力から求めない");
    }
}
