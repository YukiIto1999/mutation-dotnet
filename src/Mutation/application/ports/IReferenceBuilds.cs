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
}
