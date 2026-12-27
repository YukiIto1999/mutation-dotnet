using System.Collections.ObjectModel;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>前回実行の保存と継承を担う port</summary>
public interface ISnapshots
{
    /// <summary>保存と生成入力が完全一致するときの、前回結果の再構築。一致しなければ不在</summary>
    /// <param name="snapshotPath">保存 file の絶対 path</param>
    /// <param name="identity">今回の再利用の同一性。全体の指紋を使い、保存に単体の source で判定した変異があれば Replay の一致も求める。確かめられない入力があれば一致を示せないので再構築しない</param>
    /// <param name="targetName">対象 project の名前</param>
    /// <returns>前回と同じ判定を持つ対象の確定結果。一致しなければ不在</returns>
    TargetResult? TryRebuild(
        string snapshotPath,
        Result<ReuseIdentity, UnverifiedInput> identity,
        string targetName
    );

    /// <summary>前回の保存から継承できる判定の取得。入力の閉包の同一性が前回と一致するときだけ継承する</summary>
    /// <param name="query">今回の入力と観測</param>
    /// <returns>継承する判定と、何も継承できない理由</returns>
    Inheritance Inherit(InheritanceQuery query);

    /// <summary>前回の保存が記す、今回の変異と同じファイル、演算子、範囲、置換の変異を検出したテストの記録の取得。記録は検出したテストの識別子か表示名</summary>
    /// <remarks>
    /// テストの実行順を決める手がかりだけに使い、判定の継承には使わない。入力の閉包が前回と違っても読む
    /// 保存の版が今回と違うか、保存を読めなければ空。同じファイルで一件だけに当たる変異に限る
    /// </remarks>
    /// <param name="snapshotPath">保存 file の絶対 path</param>
    /// <param name="mutants">今回の全変異</param>
    /// <returns>変異の連番から前回の検出テストの記録への対応</returns>
    IReadOnlyDictionary<MutantId, string> PriorKillers(
        string snapshotPath,
        IReadOnlyList<Mutant> mutants
    );

    /// <summary>判定の確定ごとの追記の開始。実行全体の判定は、返した記録の Commit で次回の継承元として保存する</summary>
    /// <param name="checkpoint">実行の前に分かっている判定を持つ、保存する内容。判定を確定していない変異は未判定で渡す</param>
    /// <returns>確定した判定を追記し、最後に保存へ畳む記録</returns>
    IVerdictJournal Begin(SnapshotSaveRequest checkpoint);
}

/// <summary>前回の判定を継承してよいかを照らし合わせる、今回の入力と観測</summary>
/// <param name="SnapshotPath">保存 file の絶対 path</param>
/// <param name="Identity">今回の再利用の同一性。閉包の同一性を使い、単体の source で判定した変異には Replay の一致も求める。確かめられない入力があれば一致を示せないので何も継承しない</param>
/// <param name="Mutants">今回の全変異</param>
/// <param name="Baseline">今回の、全件が成功した元のテストの観測</param>
public sealed record InheritanceQuery(
    string SnapshotPath,
    Result<ReuseIdentity, UnverifiedInput> Identity,
    IReadOnlyList<Mutant> Mutants,
    BaselineProfile Baseline
)
{
    /// <summary>今回、単体の source で判定する変異。前回も同じ方法で判定した変異だけが継承する</summary>
    public IReadOnlySet<MutantId> SourceReplayed { get; init; } = ReadOnlySet<MutantId>.Empty;
}

/// <summary>前回の保存との照合の結果</summary>
/// <param name="Verdicts">変異の連番から継承する判定への対応</param>
/// <param name="Gap">入力の同一性が一致せず、何も継承できない理由。一致していれば不在</param>
public sealed record Inheritance(
    IReadOnlyDictionary<MutantId, MutantVerdict> Verdicts,
    InheritanceGap? Gap
);

/// <summary>保存する内容一式</summary>
/// <param name="Mutants">全変異</param>
/// <param name="Verdicts">変異の連番から確定結果への対応</param>
/// <param name="Baseline">全件が成功した元のテストの観測</param>
/// <param name="Identity">再利用の同一性。確かめられない入力があれば、保存は全体の再構築にも変異ごとの継承にも根拠を持たない。判定を確定できなかった変異が残る保存は、全体の指紋を保存せず、変異ごとの継承に使う同一性だけを保存する</param>
/// <param name="SnapshotPath">書き出す file の絶対 path</param>
public sealed record SnapshotSaveRequest(
    IReadOnlyList<Mutant> Mutants,
    IReadOnlyDictionary<MutantId, MutantVerdict> Verdicts,
    BaselineProfile Baseline,
    Result<ReuseIdentity, UnverifiedInput> Identity,
    string SnapshotPath
)
{
    /// <summary>単体の source で判定する変異。一括で織り込んだ assembly の被覆を持たない</summary>
    public IReadOnlySet<MutantId> SourceReplayed { get; init; } = ReadOnlySet<MutantId>.Empty;

    /// <summary>元のテストの観測に無く、単体の source の実行が名簿に足したテスト</summary>
    public IReadOnlyList<TestCaseInfo> AddedTests { get; init; } = [];
}
