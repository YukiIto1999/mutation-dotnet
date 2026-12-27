using Mutation.Domain;

namespace Mutation.Application;

/// <summary>対象の入力の内容から、再利用の同一性と、走行の間の置き換わりの見張りを作る port</summary>
public interface IFingerprints
{
    /// <summary>走行一回の間、全ての対象で変わらない入力の捕捉</summary>
    /// <remarks>
    /// engine と compiler の assembly、渡された worker の host 実行体と worker assembly の directory の全 file、runtime の版、実行環境、設定を、走行のたびに読み直す
    /// 読めない入力が一つでもあれば、同一性を示せないので不在を返す
    /// </remarks>
    /// <param name="settings">変異の集合と判定を左右する設定。構造のまま直列化して同一性に含める</param>
    /// <param name="outputDirectory">engine 自身が成果物を書く directory。test の directory の中にあっても、test の閉包に入れない</param>
    /// <param name="worker">この走行が test を動かす worker の実体。呼び出し側が起動に使う値と同じものを渡す</param>
    /// <returns>走行の間共通の入力の閉包の部分。入力を読めなければ不在</returns>
    RunClosure? Capture(ReuseSettings settings, string outputDirectory, WorkerHost worker);

    /// <summary>対象一件の入力の、今の内容の観測</summary>
    /// <remarks>同一性と見張りは、同じ一回の読み取りから作る。別々に読むと、二つの間に置き換わった入力の同一性を、走行が使う内容のものと取り違える</remarks>
    /// <param name="run">Capture が返した走行の間共通の部分。不在なら、同一性を示せないので見張りだけを作る</param>
    /// <param name="invocation">対象 project の csc 呼び出し</param>
    /// <param name="graph">対象とテストと、それらが参照する project の入力</param>
    /// <param name="testAssemblyPath">テスト assembly の絶対 path。その directory の内容を閉包に含める</param>
    /// <param name="changes">差分運用の基点から変わった行。差分運用でなければ不在</param>
    /// <param name="selection">差分運用で選んだ変異候補の範囲を見分ける鍵。全体の指紋にだけ含める。差分運用でなければ空</param>
    /// <returns>再利用の同一性と、今の内容を基準にした見張り</returns>
    TargetInputs Observe(
        RunClosure? run,
        CscInvocation invocation,
        TargetGraph graph,
        string testAssemblyPath,
        ChangedLines? changes,
        string selection
    );
}

/// <summary>一回の読み取りで得た、対象一件の入力の観測</summary>
/// <param name="Identity">再利用の同一性。閉包の入力を一つでも読めなければ不在</param>
/// <param name="Watch">読み取った内容を基準にした見張り</param>
public sealed record TargetInputs(ReuseIdentity? Identity, IInputWatch Watch);
