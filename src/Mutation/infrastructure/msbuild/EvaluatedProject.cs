namespace Mutation.Infrastructure.Msbuild;

/// <summary>solution の project 一件の評価</summary>
/// <param name="Path">project の絶対 path</param>
/// <param name="Evaluations">target framework ごとの評価</param>
internal sealed record EvaluatedProject(string Path, IReadOnlyList<ProjectEvaluation> Evaluations)
{
    /// <summary>どれかの target framework の評価がテスト project と示すか</summary>
    public bool IsTest { get; } =
        Evaluations.Any(evaluation =>
            evaluation.IsTrue("IsTestProject") || evaluation.IsTrue("IsTestingPlatformApplication")
        );
}
