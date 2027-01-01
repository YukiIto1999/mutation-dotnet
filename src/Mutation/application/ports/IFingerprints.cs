using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>対象の入力の内容から再利用の同一性と走行中の置き換わりの見張りを作る port</summary>
public interface IFingerprints
{
    /// <summary>走行一回の間全ての対象で変わらない入力の捕捉</summary>
    /// <remarks>
    /// 走行のたびに engine と compiler の assembly を読み直し
    /// 渡された worker の host 実行体と worker assembly の directory の全 file も走行のたびに読み直し
    /// runtime の版と実行環境と設定も走行のたびに読み直し
    /// 確かめられない入力が一つでもあれば同一性を示せないのでその入力を失敗として返却
    /// </remarks>
    /// <param name="settings">
    /// 変異の集合と判定を左右する設定
    /// 構造のまま直列化して同一性に含める設定
    /// </param>
    /// <param name="outputDirectory">
    /// engine 自身が成果物を書く directory
    /// test の directory の中にあっても test の閉包からは除外
    /// </param>
    /// <param name="worker">
    /// この走行が test を動かす worker の実体
    /// 渡すのは呼び出し側が起動に使う値と同じもの
    /// </param>
    /// <returns>
    /// 成功なら入力の閉包のうち走行の間共通の部分
    /// 失敗なら確かめられなかった入力
    /// </returns>
    Result<RunClosure, UnverifiedInput> Capture(
        ReuseSettings settings,
        string outputDirectory,
        WorkerHost worker
    );

    /// <summary>対象一件について入力の今の内容を観測</summary>
    /// <remarks>
    /// 同一性と見張りは同じ一回の読み取りから作成
    /// 別々に読むと二つの読み取りの間に置き換わった入力の同一性を走行が使う内容のものと取り違え
    /// </remarks>
    /// <param name="run">
    /// Capture の結果
    /// 失敗なら同一性を示せないので見張りだけを作り同一性の失敗は元の失敗のまま
    /// </param>
    /// <param name="invocation">対象 project の csc 呼び出し</param>
    /// <param name="graph">対象とテストとそれらが参照する project の入力</param>
    /// <param name="testAssemblyPath">
    /// テスト assembly の絶対 path
    /// その directory の内容は閉包の一部
    /// </param>
    /// <param name="changes">差分運用の基点から変わった行(差分運用でなければ不在)</param>
    /// <param name="selection">
    /// 差分運用で選んだ変異候補の範囲を見分ける鍵(差分運用でなければ空)
    /// 鍵を含めるのは全体の指紋だけ
    /// </param>
    /// <returns>再利用の同一性と見張り(見張りの基準は今の内容)</returns>
    TargetInputs Observe(
        Result<RunClosure, UnverifiedInput> run,
        CscInvocation invocation,
        TargetGraph graph,
        string testAssemblyPath,
        ChangedLines? changes,
        string selection
    );
}

/// <summary>一回の読み取りで得た対象一件の入力の観測</summary>
/// <param name="Identity">
/// 成功なら再利用の同一性
/// 失敗なら閉包の入力のうち確かめられなかったもの
/// </param>
/// <param name="Watch">読み取った内容を基準にした見張り</param>
public sealed record TargetInputs(
    Result<ReuseIdentity, UnverifiedInput> Identity,
    IInputWatch Watch
);
