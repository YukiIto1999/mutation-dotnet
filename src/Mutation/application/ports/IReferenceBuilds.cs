using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>作業領域の通常の build と、対象の compiler 呼出しとテストの起動の特定を担う port</summary>
public interface IReferenceBuilds
{
    /// <summary>build の失敗を表す段階の名前。この段階の失敗だけが compile の失敗である</summary>
    /// <remarks>
    /// 非零終了の build の全ての error が、csc に渡した source の行を指す compiler の診断である場合に限る。
    /// 対照の build を渡したときは、その error を記録した csc の引数が対照と一致することも求める。
    /// 位置の無い診断 (参照の欠落、analyzer の例外、generator の失敗など)、compiler の外の error、対照と異なる compiler 入力は、この段階にしない
    /// </remarks>
    const string BuildStage = "build";

    /// <summary>元の build の csc と同じ compiler の検査器が編集を拒否した段階の名前。通常の build に戻した場合と同じ compile の失敗である</summary>
    const string ProbeStage = "compiler-probe";

    /// <summary>元の build を済ませた作業領域での増分 build</summary>
    /// <remarks>参照用の形が変わらない編集では利用側の csc が省かれ binlog から特定できないので、テストの起動は元の build の特定を使い、ここでは特定しない</remarks>
    /// <param name="projects">作業領域での対象とテストの project</param>
    /// <param name="evidenceDirectory">binlog を置く directory</param>
    /// <param name="control">同じ作業領域で成功した無変異の build の binlog</param>
    /// <param name="timeout">子 process 一つの期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>build できなければ段階の名前付きの失敗、できれば不在</returns>
    Task<ReferenceFailure?> RebuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string control,
        TimeSpan timeout,
        CancellationToken cancellation
    );

    /// <summary>テスト project の build と、対象とテストの特定</summary>
    /// <param name="projects">作業領域での対象とテストの project</param>
    /// <param name="evidenceDirectory">binlog を置く directory</param>
    /// <param name="control">同じ配置の作業領域で成功した無変異の build の binlog。無変異の build 自身では不在</param>
    /// <param name="timeout">子 process 一つの期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>build の成果か、段階の名前付きの失敗</returns>
    Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string? control,
        TimeSpan timeout,
        CancellationToken cancellation
    );

    /// <summary>対象を compile した build の csc と同じ Roslyn を読み込んだ検査器での、各変異の編集の compile の失敗の確認</summary>
    /// <remarks>
    /// 作業領域を作らず、記録された引数から組み立てた compilation の中で編集を当てる。拒否を確定できなかった変異は通常の基準経路で確かめる。
    /// 検査器は全ての変異を調べ終えたら止める
    /// </remarks>
    /// <param name="binlogPath">対象を compile した build の binlog</param>
    /// <param name="sut">対象の csc の呼出し</param>
    /// <param name="mutants">source の編集で表せる変異</param>
    /// <param name="emitDirectory">受け入れた変異の assembly を、変異の連番の名前の下位 directory に書く directory。書かせなければ不在</param>
    /// <param name="probed">検査器が変異一件を調べ終えるたびに呼ぶ通知先。検査器を使えず全件を同じ理由で確定できないときは呼ばない</param>
    /// <param name="timeout">検査器の応答一つを待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>mutants と同じ順の、拒否、受け入れ、確定できない理由のいずれか</returns>
    Task<IReadOnlyList<CompilerBranch>> ProbeAsync(
        string binlogPath, CscInvocation sut, IReadOnlyList<Mutant> mutants, string? emitDirectory, Action probed, TimeSpan timeout, CancellationToken cancellation);

    /// <summary>csc の後で対象の中間 assembly を書き換えうる task の検出</summary>
    /// <remarks>
    /// 対象 project の csc より後に始まった task のうち、読むか写すだけと知られた task 以外が中間 assembly の path を受け取れば、
    /// IL の書き換えや署名の疑いとする。binlog を読めないか csc の記録を見つけられなければ、疑いと同じに扱う
    /// </remarks>
    /// <param name="binlogPath">対象を compile した build の binlog</param>
    /// <param name="sut">対象の csc の呼出し</param>
    /// <returns>書き換えの疑いか判定できない理由。疑いが無ければ不在</returns>
    string? AssemblyRewrite(string binlogPath, CscInvocation sut);
}
