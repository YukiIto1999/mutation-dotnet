using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>binlog からの対象特定を担う port</summary>
public interface ILocateTargets
{
    /// <summary>対象 project の csc 呼び出しとテスト assembly の実行時 path と、build が示す project の入力の特定</summary>
    /// <remarks>
    /// 実行された compile の保存と増分 build で省略された compile の内容照合
    /// 補えるのは 現在の評価と記録時の評価が一致し 入力と成果物の内容が記録時と一致する場合だけ それ以外は compile の記録が無いものとしての扱い
    /// </remarks>
    /// <param name="binlogPath">読み取る binlog の path</param>
    /// <param name="workDirectory">compile の記録を置く作業 directory</param>
    /// <returns>同じ build の記録から各対象の compile とテスト配置を特定する関数</returns>
    Func<TargetProjects, Result<LocatedTarget, PipelineFailure>> FromBuild(string binlogPath, string workDirectory);
}
