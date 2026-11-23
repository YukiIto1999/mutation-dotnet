using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>全対象の build とその binlog の取得を担う port</summary>
public interface IBinlogBuilds
{
    /// <summary>増分 build の binlog の取得</summary>
    /// <param name="projects">対象とテストの project の特定の列</param>
    /// <param name="workDirectory">binlog と compile の記録を置く作業 directory</param>
    /// <returns>成功なら binlog の path、失敗なら build 出力付きの失敗</returns>
    Task<Result<string, PipelineFailure>> BuildAsync(IReadOnlyList<TargetProjects> projects, string workDirectory);

    /// <summary>増分 build を無効化した再 build の binlog の取得</summary>
    /// <param name="projects">再 build する対象とテストの project の特定の列</param>
    /// <param name="workDirectory">binlog と compile の記録を置く作業 directory</param>
    /// <returns>成功なら binlog の path、失敗なら build 出力付きの失敗</returns>
    Task<Result<string, PipelineFailure>> RebuildAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory
    );
}
