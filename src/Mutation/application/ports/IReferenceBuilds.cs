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

    /// <summary>compiler の分岐が編集を拒否した段階の名前。通常の build に戻した場合と同じ compile の失敗である</summary>
    const string BranchStage = "compiler-branch";

    /// <summary>元の build の csc と同じ compiler の検査器が編集を拒否した段階の名前。通常の build に戻した場合と同じ compile の失敗である</summary>
    const string ProbeStage = "compiler-probe";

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

    /// <summary>元の build が対象の compile に使った csc の、同じ引数と作業 directory での新しい process の起動</summary>
    /// <remarks>呼び出し側が作業領域の文書に編集を当ててから呼び、終わったら戻す。成功した csc の出力は元の build の中間出力を上書きする</remarks>
    /// <param name="original">同じ作業領域で成功した元の build</param>
    /// <param name="document">編集を当てた作業領域での文書の絶対 path</param>
    /// <param name="timeout">子 process 一つの期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>拒否、受け入れ、確定できない理由のいずれか</returns>
    Task<CompilerBranch> BranchAsync(ReferenceBuild original, string document, TimeSpan timeout, CancellationToken cancellation);

    /// <summary>対象を compile した build の csc と同じ Roslyn を読み込んだ検査器での、各変異の編集の compile の失敗の確認</summary>
    /// <remarks>
    /// 作業領域を作らず、記録された引数から組み立てた compilation の中で編集を当てる。拒否を確定できなかった変異は通常の基準経路で確かめる。
    /// 検査器は全ての変異を調べ終えたら止める
    /// </remarks>
    /// <param name="binlogPath">対象を compile した build の binlog</param>
    /// <param name="sut">対象の csc の呼出し</param>
    /// <param name="mutants">source の編集で表せる変異</param>
    /// <param name="emitDirectory">受け入れた変異の assembly を、変異の連番の名前の下位 directory に書く directory。書かせなければ不在</param>
    /// <param name="timeout">検査器の応答一つを待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>mutants と同じ順の、拒否、受け入れ、確定できない理由のいずれか</returns>
    Task<IReadOnlyList<CompilerBranch>> ProbeAsync(
        string binlogPath, CscInvocation sut, IReadOnlyList<Mutant> mutants, string? emitDirectory, TimeSpan timeout, CancellationToken cancellation);
}
