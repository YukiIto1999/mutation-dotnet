using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>全対象の一度の build と csc 呼び出しの特定 csc が走らず記録でも補えなかった対象だけ再 build する準備処理</summary>
/// <param name="builds">binlog 付き build の port</param>
/// <param name="locations">対象特定の port</param>
public sealed class PrepareTarget(IBinlogBuilds builds, ILocateTargets locations)
{
    /// <summary>build → 特定 → 見つからなかった対象と、参照する project の compile 記録が欠けた対象だけ再 build → 特定、の遂行</summary>
    /// <remarks>
    /// build の失敗は全対象に及ぶ失敗 特定の失敗は対象ごとの失敗
    /// 増分 build で compile を省かれた project は binlog に compiler 呼出しが現れず その変更を見落とすので 特定が前回までの実際の compile の記録との内容の一致で補う
    /// 記録で補えない対象だけを --no-incremental の再 build で補い その compile も記録する
    /// </remarks>
    /// <param name="projects">対象とテストの project の特定の列</param>
    /// <param name="workDirectory">binlog を置く作業 directory</param>
    /// <returns>成功なら入力と同じ順の対象ごとの準備の結果</returns>
    public async Task<Result<IReadOnlyList<Result<PreparedProject, PipelineFailure>>, PipelineFailure>> ExecuteAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory
    )
    {
        var built = await builds.BuildAsync(projects, workDirectory).ConfigureAwait(false);
        if (built.IsFailed(out var buildFailure, out var binlogPath))
        {
            return buildFailure;
        }

        var located = Locate(binlogPath, projects, workDirectory);
        var missing = projects
            .Where(project => NeedsRebuild(located[project]))
            .ToArray();
        if (missing.Length == 0)
        {
            return Assemble(projects, located);
        }

        var rebuilt = await builds.RebuildAsync(missing, workDirectory).ConfigureAwait(false);
        if (rebuilt.IsFailed(out var rebuildFailure, out var rebuiltBinlogPath))
        {
            return rebuildFailure;
        }

        foreach (var (project, result) in Locate(rebuiltBinlogPath, missing, workDirectory))
        {
            located[project] = result;
        }

        return Assemble(projects, located);
    }

    /// <summary>対象の特定を、再 build で補う必要があるか。特定できなかった対象と、参照する project の compile 記録が欠けた対象</summary>
    private static bool NeedsRebuild(Result<PreparedProject, PipelineFailure> located) =>
        located.IsFailed(out var failure, out var prepared)
            ? failure.Failure is not PipelineFailure.TargetFrameworkUnresolved
            : prepared.Graph.UnbuiltProjects.Count > 0;

    /// <summary>一つの binlog からの対象ごとの特定</summary>
    private Dictionary<TargetProjects, Result<PreparedProject, PipelineFailure>> Locate(
        string binlogPath,
        IReadOnlyList<TargetProjects> projects,
        string workDirectory
    )
    {
        var located = new Dictionary<TargetProjects, Result<PreparedProject, PipelineFailure>>();
        var locate = locations.FromBuild(binlogPath, workDirectory);
        foreach (var project in projects)
        {
            var location = locate(project);
            located[project] = location.IsFailed(out var failed, out var found)
                ? failed
                : Result.Succeeded(new PreparedProject(project, found.Sut, found.TestAssembly, found.Graph));
        }

        return located;
    }

    /// <summary>入力順への組み直し</summary>
    private static Result<IReadOnlyList<Result<PreparedProject, PipelineFailure>>, PipelineFailure> Assemble(
        IReadOnlyList<TargetProjects> projects,
        Dictionary<TargetProjects, Result<PreparedProject, PipelineFailure>> located
    ) =>
        Result.Succeeded<IReadOnlyList<Result<PreparedProject, PipelineFailure>>>(
            [.. projects.Select(project => located[project])]
        );
}

/// <summary>build と特定を終えた対象一件</summary>
/// <param name="Projects">対象とテストの project の特定</param>
/// <param name="Sut">対象 project の csc 呼び出し</param>
/// <param name="TestAssembly">テスト assembly の実行時 path</param>
/// <param name="Graph">対象とテストと、それらが参照する project の入力</param>
public sealed record PreparedProject(TargetProjects Projects, CscInvocation Sut, string TestAssembly, TargetGraph Graph);
