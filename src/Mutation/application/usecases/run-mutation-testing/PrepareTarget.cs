using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>全対象の一度の build とその binlog からの対象ごとの特定</summary>
/// <param name="builds">binlog 付き build の port</param>
/// <param name="locations">対象特定の port</param>
public sealed class PrepareTarget(IBinlogBuilds builds, ILocateTargets locations)
{
    /// <summary>build と特定の遂行</summary>
    /// <remarks>
    /// build と binlog の読み取りの失敗は全対象に及ぶ失敗
    /// 特定の失敗は対象ごとの失敗
    /// </remarks>
    /// <param name="projects">対象とテストの project の特定の列</param>
    /// <param name="workDirectory">binlog を置く作業 directory</param>
    /// <param name="cancellation">実行中の SDK build を中断する要求</param>
    /// <returns>成功なら入力と同じ順の対象ごとの準備の結果</returns>
    public async Task<
        Result<IReadOnlyList<Result<PreparedProject, PipelineFailure>>, PipelineFailure>
    > ExecuteAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory,
        CancellationToken cancellation = default
    )
    {
        var built = await builds
            .BuildAsync(projects, workDirectory, cancellation)
            .ConfigureAwait(false);
        if (built.IsFailed(out var buildFailure, out var binlogPath))
        {
            return buildFailure;
        }

        return locations.Locate(binlogPath, projects).IsFailed(out var unreadable, out var located)
            ? unreadable
            : Result.Succeeded<IReadOnlyList<Result<PreparedProject, PipelineFailure>>>([
                .. projects.Zip(
                    located,
                    (project, target) => Prepared(project, target, binlogPath)
                ),
            ]);
    }

    /// <summary>対象一件の特定の結果から準備の結果への写像</summary>
    private static Result<PreparedProject, PipelineFailure> Prepared(
        TargetProjects project,
        Result<LocatedTarget, PipelineFailure> located,
        string binlogPath
    ) =>
        located.IsFailed(out var failure, out var found)
            ? failure
            : Result.Succeeded(
                new PreparedProject(project, found.Sut, found.TestAssembly, found.Graph, binlogPath)
                {
                    TestRunner = found.TestRunner,
                }
            );
}

/// <summary>build と特定を終えた対象一件</summary>
/// <param name="Projects">対象とテストの project の特定</param>
/// <param name="Sut">対象 project の csc 呼び出し</param>
/// <param name="TestAssembly">テスト assembly の実行時 path</param>
/// <param name="Graph">対象とテストとそれらが参照する project の入力</param>
/// <param name="BinlogPath">対象の csc の起動を記録した build の binlog</param>
public sealed record PreparedProject(
    TargetProjects Projects,
    CscInvocation Sut,
    string TestAssembly,
    TargetGraph Graph,
    string BinlogPath
)
{
    /// <summary>テスト assembly を生成した評価の起動方式</summary>
    internal NativeRunner? TestRunner { get; init; }
}
