using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>binlog からの対象特定を担う port</summary>
public interface ILocateTargets
{
    /// <summary>対象ごとに対象 project の csc 呼び出しとテスト assembly の実行時 path と build が示す project の入力を特定</summary>
    /// <param name="binlogPath">成功した build が書いた binlog の path</param>
    /// <param name="projects">対象とテストの project の特定の列</param>
    /// <returns>
    /// 成功なら入力と同じ順に並ぶ対象ごとの特定の結果
    /// binlog を読めなければ全対象に及ぶ失敗
    /// </returns>
    Result<IReadOnlyList<Result<LocatedTarget, PipelineFailure>>, PipelineFailure> Locate(
        string binlogPath,
        IReadOnlyList<TargetProjects> projects
    );
}
