using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>
/// 検査対象の変異一式の提供を担う port
/// 準備と生成の二段構成(両者の間に前回結果の照合を挿入可能)
/// </summary>
public interface IMutantSource
{
    /// <summary>対象の build と特定・差分運用の基点からの差分の解決・再利用の同一性の算出(build は一度だけ)</summary>
    /// <remarks>
    /// build の失敗は全対象に及ぶ失敗
    /// 特定と差分の解決の失敗は対象ごとの失敗
    /// 解決した差分を含む指紋
    /// 変更行の部分集合か `--mutate` の走行では build の前の評価で変異を一件も作らないと決まった対象は build なし
    /// その対象は <see cref="PreparedTarget.Unbuilt"/> に理由を持たせて返却
    /// </remarks>
    /// <param name="targets">対象とテストの project の指定の列</param>
    /// <param name="layout">変異対象の選別と今回の build と永続的な compiler 入力記録の置き場</param>
    /// <param name="execution">
    /// 実行と判定の制御
    /// このうち判定を左右する設定は同一性の一部
    /// 同時実行数や前回の保存を読むかの指定は同一性の対象外
    /// </param>
    /// <param name="host">
    /// この走行が worker を起動する host
    /// 同一性へ畳む worker の実体はこの値が指すもの
    /// </param>
    /// <param name="cancellation">対象の準備を中断する要求</param>
    /// <returns>
    /// 成功なら入力と同じ順に並ぶ対象ごとの準備の結果
    /// 失敗なら全対象に及ぶ理由
    /// </returns>
    Task<
        Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure>
    > PrepareAsync(
        IReadOnlyList<TargetProjects> targets,
        RunLayout layout,
        ExecutionSettings execution,
        WorkerHost host,
        CancellationToken cancellation = default
    );
}

/// <summary>準備済みの対象の素性</summary>
/// <param name="Request">元になった対象の指定</param>
/// <param name="TestAssemblyPath">テスト assembly の絶対 path</param>
/// <param name="TargetAssemblyName">差し替え対象 assembly の単純名</param>
/// <param name="Identity">
/// 再利用の同一性(入力を確かめられなかった場合はその入力)
/// 確かめられなければ全体の再構築も変異ごとの継承もなし
/// </param>
/// <param name="Selection">`--since` の実行で変異候補をどの範囲に選んだかの記録(差分運用でなければ不在)</param>
public abstract record PreparedTarget(
    TargetProjects Request,
    string TestAssemblyPath,
    string TargetAssemblyName,
    Result<ReuseIdentity, UnverifiedInput> Identity,
    CandidateSelection? Selection
)
{
    /// <summary>テスト assembly を生成した評価の起動方式</summary>
    internal NativeRunner? TestRunner { get; init; }

    /// <summary>
    /// 対象とテストが推移的に参照する project の絶対 path
    /// 基準経路の作業領域へは参照先を含む作業木も複写
    /// </summary>
    public IReadOnlyList<string> ReferencedProjects { get; init; } = [];

    /// <summary>
    /// build の前に変異を一件も作らないと決まり build しなかった理由
    /// build した対象では不在
    /// 理由があれば生成も検査もなし
    /// </summary>
    public UnbuiltReason? Unbuilt { get; init; }

    /// <summary>変異を生成する対象の compile の記録(build しなかった対象では不在)</summary>
    public CscInvocation? Subject { get; init; }

    /// <summary>
    /// 対象を特定した build の binlog
    /// compile の検査器が探すのは csc の起動と source を読む他の処理
    /// build しなかった対象では不在
    /// </summary>
    public string? SubjectBinlog { get; init; }

    /// <summary>この準備の前提にした入力における内容の置き換わりの見張り</summary>
    public IInputWatch Inputs { get; init; } = UnwatchedInputs.Instance;

    /// <summary>この準備で確定した入力からの変異 assembly の生成</summary>
    /// <param name="mutatedDirectory">変異 assembly を書き出す directory</param>
    /// <param name="cancellation">変異生成を中断する要求</param>
    /// <returns>成功なら成果一式(失敗なら診断付きの失敗)</returns>
    public abstract Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
        string mutatedDirectory,
        CancellationToken cancellation
    );
}
