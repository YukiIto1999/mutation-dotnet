using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>作業領域の通常の build と、対象の compiler 呼出しとテストの起動の特定を担う port</summary>
public interface IReferenceBuilds
{
    /// <summary>build の失敗を表す段階の名前。この段階の失敗だけが compile の失敗である</summary>
    const string BuildStage = "build";

    /// <summary>テスト project の build と、対象とテストの特定</summary>
    /// <param name="projects">作業領域での対象とテストの project</param>
    /// <param name="evidenceDirectory">binlog を置く directory</param>
    /// <param name="timeout">子 process 一つの期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>build の成果か、段階の名前付きの失敗</returns>
    Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        TimeSpan timeout,
        CancellationToken cancellation
    );
}
