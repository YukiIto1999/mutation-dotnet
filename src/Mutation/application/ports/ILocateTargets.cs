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
    /// <param name="required">この build 自身の compiler 呼び出しを必要とする評価</param>
    /// <returns>対象特定と限定した再 build に使える評価</returns>
    BuildInspection FromBuild(string binlogPath, string workDirectory, IReadOnlyList<ProjectRefresh>? required = null);
}

/// <summary>一つの build の対象特定と補完可能な欠落</summary>
/// <param name="Locate">同じ build から対象を特定する関数</param>
/// <param name="Refresh">実際の SDK 評価で Clean できる欠落の集合。限定できなければ空</param>
/// <param name="CompiledRequired">要求した全評価に今回の実 compile があったか</param>
public sealed record BuildInspection(
    Func<TargetProjects, Result<LocatedTarget, PipelineFailure>> Locate, IReadOnlyList<ProjectRefresh> Refresh, bool CompiledRequired
);

/// <summary>強制的に compile を取り直す SDK project instance</summary>
/// <param name="ProjectFile">実際に評価された project の絶対 path</param>
/// <param name="TargetFramework">当該 compile の評価が選んだ TFM</param>
/// <param name="GlobalProperties">当該 instance の global property</param>
public sealed record ProjectRefresh(string ProjectFile, string TargetFramework, IReadOnlyDictionary<string, string> GlobalProperties);
