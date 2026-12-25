using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>基準経路の、元の root 群を隔離した作業領域へ写す port</summary>
public interface IReferenceWorkspaces
{
    /// <summary>root 群と作業 directory の検査と、元の source の一度だけの複写</summary>
    /// <param name="roots">複写する root の絶対 path。空なら対象 project を含む git の作業木の root</param>
    /// <param name="scratch">作業 directory。存在してはならない。不在なら一時 directory の下に新しく作る</param>
    /// <param name="projects">root の中にあるべき project の絶対 path</param>
    /// <param name="omissions">根拠を確かめずに省くと利用者が宣言した無視対象</param>
    /// <param name="output">道具が報告と中間物を書く directory の絶対 path。中の追跡していない file は複写しない</param>
    /// <returns>作業領域の配置か、複写の前提を満たさない失敗</returns>
    Result<ReferenceLayout, ReferenceFailure> Prepare(
        IReadOnlyList<string> roots,
        string? scratch,
        IReadOnlyList<string> projects,
        IgnoredOmissions omissions,
        string output
    );

    /// <summary>作業領域を消して原本から写し直す</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <returns>写し直した配置か失敗</returns>
    Result<ReferenceLayout, ReferenceFailure> Materialize(ReferenceLayout layout);

    /// <summary>複写しなかった無視対象に、build とテストの入力でありうるものが無いことの確認</summary>
    /// <param name="layout">元の作業木と成功した build の作業領域の対応</param>
    /// <param name="binlog">隔離した元の build の評価を持つ binlog</param>
    /// <returns>無視対象を安全に省略できなければ入力の失敗</returns>
    ReferenceFailure? CheckIgnoredInputs(ReferenceLayout layout, string binlog);

    /// <summary>作業領域の文書への単体変異の編集の適用。文書の内容が候補の列挙時と同じことを確かめる</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="mutant">適用する候補</param>
    /// <returns>適用した配置か失敗</returns>
    Result<ReferenceLayout, ReferenceFailure> Apply(ReferenceLayout layout, ReferenceMutant mutant);

    /// <summary>作業領域の文書一件を原本の内容へ戻す</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="document">作業領域での文書の絶対 path</param>
    /// <returns>戻せなければ失敗、戻せれば不在</returns>
    ReferenceFailure? Restore(ReferenceLayout layout, string document);

    /// <summary>テストの実行の直前の作業領域の状態の記録</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <returns>file と directory の状態</returns>
    WorkspaceMark Mark(ReferenceLayout layout);

    /// <summary>テストの実行が作業領域に足した file と directory の除去</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="mark">実行の直前の状態</param>
    /// <returns>既存の file を変えたか消していて、足した分を消すだけでは戻らなければ失敗、戻れば不在</returns>
    ReferenceFailure? Settle(ReferenceLayout layout, WorkspaceMark mark);

    /// <summary>作業 directory の除去</summary>
    /// <param name="layout">作業領域の配置</param>
    void Remove(ReferenceLayout layout);
}
