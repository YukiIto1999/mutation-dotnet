using Mutation.Application;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>build しない project の Compile item を MSBuild の評価で読み取る処理</summary>
/// <remarks>restore せずに評価するため評価結果には restore の生成物が足す item なし</remarks>
public sealed class ProjectEvaluations : IProjectEvaluations
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<IReadOnlyList<string>?>> CompileItemsAsync(
        IReadOnlyList<string> projects,
        string configuration,
        CancellationToken cancellation
    )
    {
        var evaluated = await new ProjectQuery(configuration, "Compile")
            .EvaluateAsync(projects, cancellation)
            .ConfigureAwait(false);
        return
        [
            .. evaluated.Select(project =>
                project.IsFailed(out _, out var frameworks)
                    ? null
                    : frameworks
                        .SelectMany(framework => framework.Items)
                        .Select(item => item.FullPath)
                        .Distinct(StringComparer.Ordinal)
                        .ToArray()
            ),
        ];
    }
}
