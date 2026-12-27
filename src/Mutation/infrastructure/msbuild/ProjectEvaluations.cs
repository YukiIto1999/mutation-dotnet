using Mutation.Application;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>MSBuild の評価による、build しない project の Compile item の読み取り</summary>
/// <remarks>restore せずに評価するので、restore の生成物が足す item は現れない</remarks>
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
