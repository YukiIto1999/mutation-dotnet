using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>一度の build からの、対象ごとの準備の検査</summary>
public sealed class PrepareTargetFacts
{
    /// <summary>build の記録から特定できる対象</summary>
    private static readonly TargetProjects Ready = new(
        Path.GetFullPath("ready.csproj"),
        Path.GetFullPath("ready.Tests.csproj"),
        "Debug"
    );

    /// <summary>build の記録から特定できない対象</summary>
    private static readonly TargetProjects Missing = new(
        Path.GetFullPath("missing.csproj"),
        Path.GetFullPath("missing.Tests.csproj"),
        "Debug"
    );

    /// <summary>一件の特定の失敗を他の対象へ及ぼさず、結果を入力の順で返すこと</summary>
    [Test]
    public async Task An_unresolved_target_keeps_its_place_and_leaves_the_others_prepared()
    {
        var preparation = new PrepareTarget(
            new Builds(Result.Succeeded("build.binlog")),
            new Locations(readable: true)
        );

        var outcome = await preparation.ExecuteAsync([Missing, Ready], "work");

        await Assert.That(outcome.IsFailed(out _, out var prepared)).IsFalse();
        await Assert.That(prepared!.Count).IsEqualTo(2);
        await Assert
            .That(
                prepared[0].IsFailed(out var unavailable, out _)
                    && unavailable.Failure
                        is PipelineFailure.CompilerArgumentsNotFound { ProjectPath: var path }
                    && path == Missing.ProjectPath
            )
            .IsTrue();
        await Assert.That(prepared[1].IsFailed(out _, out var ready)).IsFalse();
        await Assert.That(ready!.Projects).IsEqualTo(Ready);
        await Assert.That(ready.Sut.ProjectFile).IsEqualTo(Ready.ProjectPath);
        await Assert.That(ready.BinlogPath).IsEqualTo("build.binlog");
    }

    /// <summary>build の失敗を、特定へ進まずに全対象の失敗にすること</summary>
    [Test]
    public async Task A_failed_build_fails_every_target()
    {
        var preparation = new PrepareTarget(
            new Builds(Result.Failed<PipelineFailure>(new PipelineFailure.BuildFailed("CS0246"))),
            new Locations(readable: true)
        );

        var outcome = await preparation.ExecuteAsync([Ready], "work");

        await Assert
            .That(
                outcome.IsFailed(out var failed, out _)
                    && failed.Failure is PipelineFailure.BuildFailed { Detail: "CS0246" }
            )
            .IsTrue();
    }

    /// <summary>読めない build の記録を、対象ごとの特定の失敗と取り違えずに全対象の失敗にすること</summary>
    [Test]
    public async Task An_unreadable_record_fails_every_target()
    {
        var preparation = new PrepareTarget(
            new Builds(Result.Succeeded("build.binlog")),
            new Locations(readable: false)
        );

        var outcome = await preparation.ExecuteAsync([Missing, Ready], "work");

        await Assert
            .That(
                outcome.IsFailed(out var failed, out _)
                    && failed.Failure
                        is PipelineFailure.BuildRecordUnreadable { BinlogPath: "build.binlog" }
            )
            .IsTrue();
    }

    /// <summary>決めた結果を返す build の制御</summary>
    /// <param name="outcome">build の結果</param>
    private sealed class Builds(Result<string, PipelineFailure> outcome) : IBinlogBuilds
    {
        /// <inheritdoc />
        public Task<Result<string, PipelineFailure>> BuildAsync(
            IReadOnlyList<TargetProjects> projects,
            string workDirectory,
            CancellationToken cancellation
        ) => Task.FromResult(outcome);
    }

    /// <summary>一件だけを特定できる記録の制御</summary>
    /// <param name="readable">記録を読めるか</param>
    private sealed class Locations(bool readable) : ILocateTargets
    {
        /// <inheritdoc />
        public Result<
            IReadOnlyList<Result<LocatedTarget, PipelineFailure>>,
            PipelineFailure
        > Locate(string binlogPath, IReadOnlyList<TargetProjects> projects) =>
            readable
                ? Result.Succeeded<IReadOnlyList<Result<LocatedTarget, PipelineFailure>>>([
                    .. projects.Select(Locate),
                ])
                : Result.Failed<PipelineFailure>(
                    new PipelineFailure.BuildRecordUnreadable(
                        binlogPath,
                        "binlog が終端の記録の前で切れている"
                    )
                );

        /// <summary>空の入力を持つ対象か、compile の記録が無い失敗</summary>
        private static Result<LocatedTarget, PipelineFailure> Locate(TargetProjects projects) =>
            projects == Ready
                ? Result.Succeeded(
                    new LocatedTarget(
                        new CscInvocation(projects.ProjectPath, [], Path.GetFullPath("ready.dll")),
                        "ready.Tests.dll",
                        new TargetGraph(
                            new ProjectInputs(projects.ProjectPath, [], []),
                            new ProjectInputs(projects.TestProjectPath, [], []),
                            [],
                            []
                        )
                    )
                )
                : Result.Failed<PipelineFailure>(
                    new PipelineFailure.CompilerArgumentsNotFound(projects.ProjectPath)
                );
    }
}
