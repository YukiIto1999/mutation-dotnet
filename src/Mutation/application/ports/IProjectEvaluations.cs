namespace Mutation.Application;

/// <summary>build せずに MSBuild の評価で project の item を読む port</summary>
public interface IProjectEvaluations
{
    /// <summary>
    /// project ごとの Compile item の絶対 path の評価
    /// target framework を複数持つ project は全ての target framework の和
    /// </summary>
    /// <param name="projects">project file の絶対 path の列</param>
    /// <param name="configuration">評価の構成</param>
    /// <param name="cancellation">評価を中断する要求</param>
    /// <returns>入力と同じ順の Compile item の絶対 path(評価できなかった project は不在)</returns>
    Task<IReadOnlyList<IReadOnlyList<string>?>> CompileItemsAsync(
        IReadOnlyList<string> projects,
        string configuration,
        CancellationToken cancellation
    );
}
