using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>作業領域の通常の build を行い対象の compiler 呼出しとテストの起動を特定する port</summary>
public interface IReferenceBuilds
{
    /// <summary>
    /// build の失敗を記録だけで source の拒否に帰属した段階の名前
    /// compile の失敗
    /// </summary>
    /// <remarks>
    /// 非零終了の build の全ての error が csc に渡した source の行を指す compiler の診断である場合に限定
    /// 対照の build を渡したときはその error を記録した csc の引数が対照と一致することも要件
    /// 位置の無い診断 (参照の欠落・analyzer の例外・generator の失敗など)・compiler の外の error・対照と異なる compiler 入力はこの段階の対象外
    /// </remarks>
    const string BuildStage = "build";

    /// <summary>非零終了の build の error を source の行に帰属できなかった段階の名前</summary>
    const string InfrastructureStage = "build-infrastructure";

    /// <summary>build が期限か出力の上限を超えたので止めた段階の名前</summary>
    const string InfrastructureTimeoutStage = InfrastructureStage + "-timeout";

    /// <summary>
    /// source の行に帰属できない失敗が無変異の build の成功を挟んで再現した段階の名前
    /// 変異による compile の失敗
    /// </summary>
    const string ReproducedStage = "build-reproduced";

    /// <summary>
    /// 元の build の csc と同じ compiler の検査器が編集を拒否した段階の名前
    /// 通常の build に戻した場合と同じ compile の失敗
    /// </summary>
    const string ProbeStage = "compiler-probe";

    /// <summary>元の build を済ませた作業領域での増分 build</summary>
    /// <remarks>参照用の形が変わらない編集では利用側の csc が省かれ binlog から特定できないのでテストの起動はここでは特定せず元の build での特定を使用</remarks>
    /// <param name="projects">作業領域での対象とテストの project</param>
    /// <param name="evidenceDirectory">binlog を置く directory</param>
    /// <param name="control">同じ作業領域で成功した無変異の build の binlog</param>
    /// <param name="timeout">子 process 一つの期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>build できなければ段階の名前付きの失敗(できれば不在)</returns>
    Task<ReferenceFailure?> RebuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string control,
        TimeSpan timeout,
        CancellationToken cancellation
    );

    /// <summary>テスト project の build と対象・テストの特定</summary>
    /// <param name="projects">作業領域での対象とテストの project</param>
    /// <param name="evidenceDirectory">binlog を置く directory</param>
    /// <param name="control">同じ配置の作業領域で成功した無変異の build の binlog(無変異の build 自身では不在)</param>
    /// <param name="timeout">子 process 一つの期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>build の成果か段階の名前付きの失敗</returns>
    Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string? control,
        TimeSpan timeout,
        CancellationToken cancellation
    );

    /// <summary>
    /// 対象を compile した build の csc と同じ Roslyn を読み込んだ検査器で各変異の編集が compile に失敗するかの確認
    /// 受け入れた変異については検査器による assembly の書き出し
    /// </summary>
    /// <remarks>
    /// 作業領域を作らずに編集を当てる場所は記録された引数から組み立てた compilation の中
    /// 拒否を確定できなかった変異は通常の基準経路での確認
    /// 対象の参照用の形が変わる変異ではテストの実行に届く利用側の csc も同じ仕方で作り直しその拒否も compile の失敗
    /// csc の後で中間の assembly を書き換えうる task がある場合か作り直しを全て追えない場合は assembly を書かずに理由を返却
    /// 全ての変異を調べ終えた時点での検査器の停止
    /// </remarks>
    /// <param name="subject">対象を compile した build と配備済みのテスト</param>
    /// <param name="mutants">source の編集で表せる変異</param>
    /// <param name="emitDirectory">受け入れた変異で変わる assembly を変異の連番を名前とする下位 directory に書く directory</param>
    /// <param name="probed">
    /// 検査器が変異一件を調べ終えるたびにその変異と結果を渡す通知先
    /// 検査器を使えず全件を同じ理由で確定できないときは通知先の呼び出しなし
    /// </param>
    /// <param name="timeout">検査器の応答一つを待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>mutants と同じ順の結果</returns>
    Task<IReadOnlyList<ProbeOutcome>> ProbeAsync(
        ProbeSubject subject,
        IReadOnlyList<Mutant> mutants,
        string emitDirectory,
        Action<Mutant, ProbeOutcome> probed,
        TimeSpan timeout,
        CancellationToken cancellation
    );
}
