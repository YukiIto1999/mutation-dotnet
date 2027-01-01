using System.Collections.ObjectModel;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>前回実行の保存と継承を担う port</summary>
public interface ISnapshots
{
    /// <summary>保存と生成入力が完全一致するときの前回結果の再構築(一致しなければ不在)</summary>
    /// <param name="snapshotPath">保存 file の絶対 path</param>
    /// <param name="identity">
    /// 今回の再利用の同一性
    /// 全体の指紋を使い保存に単体の source で判定した変異があれば Replay の一致も必要
    /// 確かめられない入力があれば一致を示せないので再構築なし
    /// </param>
    /// <param name="targetName">対象 project の名前</param>
    /// <returns>前回と同じ判定を持つ対象の確定結果(一致しなければ不在)</returns>
    TargetResult? TryRebuild(
        string snapshotPath,
        Result<ReuseIdentity, UnverifiedInput> identity,
        string targetName
    );

    /// <summary>
    /// 前回の保存から継承できる判定の取得
    /// 入力の閉包の同一性が前回と一致するときだけの継承
    /// </summary>
    /// <param name="query">今回の入力と観測</param>
    /// <returns>継承する判定と何も継承できない理由</returns>
    Inheritance Inherit(InheritanceQuery query);

    /// <summary>
    /// 今回の変異とファイル・演算子・範囲・置換が同じ変異を検出したテストについて前回の保存が記す記録の取得
    /// 記録は検出したテストの識別子か表示名
    /// </summary>
    /// <remarks>
    /// 用途はテストの実行順を決める手がかりだけ(判定の継承には不使用)
    /// 入力の閉包が前回と違っても記録は読み取りの対象
    /// 保存の版が今回と違うか保存を読めなければ空
    /// 対象は同じファイルで一件だけに当たる変異に限定
    /// </remarks>
    /// <param name="snapshotPath">保存 file の絶対 path</param>
    /// <param name="mutants">今回の全変異</param>
    /// <returns>変異の連番から前回の検出テストの記録への対応</returns>
    IReadOnlyDictionary<MutantId, string> PriorKillers(
        string snapshotPath,
        IReadOnlyList<Mutant> mutants
    );

    /// <summary>
    /// 判定の確定ごとの追記の開始
    /// 実行全体の判定は返した記録の Commit で次回の継承元として保存
    /// </summary>
    /// <param name="checkpoint">
    /// 実行の前に分かっている判定を持つ保存内容
    /// 判定を確定していない変異は未判定として引き渡し
    /// </param>
    /// <returns>確定した判定を追記して最後に保存へ畳む記録</returns>
    IVerdictJournal Begin(SnapshotSaveRequest checkpoint);
}

/// <summary>前回の判定を継承してよいかを照らし合わせる今回の入力と観測</summary>
/// <param name="SnapshotPath">保存 file の絶対 path</param>
/// <param name="Identity">
/// 今回の再利用の同一性
/// 閉包の同一性を使い単体の source で判定した変異には Replay の一致も必要
/// 確かめられない入力があれば一致を示せないので継承は一切なし
/// </param>
/// <param name="Mutants">今回の全変異</param>
/// <param name="Baseline">今回の元のテスト全件が成功したときの観測</param>
public sealed record InheritanceQuery(
    string SnapshotPath,
    Result<ReuseIdentity, UnverifiedInput> Identity,
    IReadOnlyList<Mutant> Mutants,
    BaselineProfile Baseline
)
{
    /// <summary>
    /// 今回単体の source で判定する変異
    /// 継承するのは前回も同じ方法で判定した変異だけ
    /// </summary>
    public IReadOnlySet<MutantId> SourceReplayed { get; init; } = ReadOnlySet<MutantId>.Empty;
}

/// <summary>前回の保存との照合の結果</summary>
/// <param name="Verdicts">変異の連番から継承する判定への対応</param>
/// <param name="Gap">入力の同一性が一致せず何も継承できない理由(一致していれば不在)</param>
public sealed record Inheritance(
    IReadOnlyDictionary<MutantId, MutantVerdict> Verdicts,
    InheritanceGap? Gap
);

/// <summary>保存する内容一式</summary>
/// <param name="Mutants">全変異</param>
/// <param name="Verdicts">変異の連番から確定結果への対応</param>
/// <param name="Baseline">全件が成功した元のテストの観測</param>
/// <param name="Identity">
/// 再利用の同一性
/// 確かめられない入力があれば保存には全体を再構築する根拠も変異ごとに継承する根拠もなし
/// 判定を確定できなかった変異が残る保存では全体の指紋を保存せず変異ごとの継承に使う同一性だけを保存
/// </param>
/// <param name="SnapshotPath">書き出す file の絶対 path</param>
public sealed record SnapshotSaveRequest(
    IReadOnlyList<Mutant> Mutants,
    IReadOnlyDictionary<MutantId, MutantVerdict> Verdicts,
    BaselineProfile Baseline,
    Result<ReuseIdentity, UnverifiedInput> Identity,
    string SnapshotPath
)
{
    /// <summary>
    /// 単体の source で判定する変異
    /// 一括で織り込んだ assembly の被覆を持たない変異
    /// </summary>
    public IReadOnlySet<MutantId> SourceReplayed { get; init; } = ReadOnlySet<MutantId>.Empty;

    /// <summary>元のテストの観測に無く単体の source の実行が名簿に足したテスト</summary>
    public IReadOnlyList<TestCaseInfo> AddedTests { get; init; } = [];
}
