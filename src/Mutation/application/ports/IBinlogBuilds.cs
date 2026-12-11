using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>全対象の build とその binlog の取得を担う port</summary>
public interface IBinlogBuilds
{
    /// <summary>増分 build の binlog の取得</summary>
    /// <param name="projects">対象とテストの project の特定の列</param>
    /// <param name="workDirectory">今回の binlog の置き場</param>
    /// <param name="cancellation">build を中断する要求</param>
    /// <returns>成功なら binlog の path、失敗なら build 出力付きの失敗</returns>
    Task<Result<string, PipelineFailure>> BuildAsync(IReadOnlyList<TargetProjects> projects, string workDirectory, CancellationToken cancellation);

    /// <summary>指定した評価の SDK 成果物を更新する通常 build の binlog の取得</summary>
    /// <param name="projects">元の build の入口</param>
    /// <param name="workDirectory">binlog の置き場</param>
    /// <param name="refresh">Clean する SDK project instance</param>
    /// <param name="cancellation">更新を中断する要求</param>
    /// <returns>成功なら binlog の path</returns>
    Task<Result<string, PipelineFailure>> RefreshAsync(
        IReadOnlyList<TargetProjects> projects, string workDirectory, IReadOnlyList<ProjectRefresh> refresh, CancellationToken cancellation
    );

    /// <summary>増分 build を無効化した再 build の binlog の取得</summary>
    /// <param name="projects">再 build する対象とテストの project の特定の列</param>
    /// <param name="workDirectory">今回の binlog の置き場</param>
    /// <param name="cancellation">再 build を中断する要求</param>
    /// <returns>成功なら binlog の path、失敗なら build 出力付きの失敗</returns>
    Task<Result<string, PipelineFailure>> RebuildAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory,
        CancellationToken cancellation
    );
}
