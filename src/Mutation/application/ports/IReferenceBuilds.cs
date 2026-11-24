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
}
