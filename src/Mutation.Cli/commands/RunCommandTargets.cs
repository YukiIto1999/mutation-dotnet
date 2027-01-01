using Mutation.Composition;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Cli.Commands;

public static partial class RunCommand
{
    /// <summary>対象の指定の組み合わせが成り立たない理由(成り立てば不在)</summary>
    /// <param name="projects">--project の値</param>
    /// <param name="tests">--test-project の値</param>
    /// <param name="solution">--solution の値</param>
    private static string? TargetsError(string[] projects, string[] tests, string? solution) =>
        (solution is null, projects.Length, tests.Length) switch
        {
            (false, 0, 0) => null,
            (false, _, _) => "--solution は --project・--test-project と併用できません。",
            (true, > 0, > 0) when projects.Length == 1 || projects.Length == tests.Length => null,
            _ =>
                $"--project と --test-project は同数を同じ順で指定するか、--project を一件にする (project {projects.Length} 件、test-project {tests.Length} 件)",
        };

    /// <summary>--solution か --project と --test-project から得る検査対象の列</summary>
    private static async Task<Result<IReadOnlyList<TargetProjects>, PipelineFailure>> TargetsAsync(
        string[] projects,
        string[] tests,
        string? solution,
        string configuration,
        string[] frameworks,
        CancellationToken cancellation
    ) =>
        solution is null
            ? Result.Succeeded<IReadOnlyList<TargetProjects>>(
                Targets(projects, tests, configuration, frameworks)
            )
            : await BuildCore
                .SolutionTargetsAsync(solution, configuration, frameworks, cancellation)
                .ConfigureAwait(false);

    /// <summary>一つの対象と複数 suite の組み合わせか対象と suite の一対一の組み合わせを選ばれた各 framework で検査する指定</summary>
    private static TargetProjects[] Targets(
        string[] projects,
        string[] tests,
        string configuration,
        string[] frameworks
    )
    {
        string?[] selected = frameworks.Length == 0 ? new string?[1] : frameworks;
        return
        [
            .. tests.SelectMany(
                (test, index) =>
                    selected.Select(tfm => new TargetProjects(
                        Path.GetFullPath(projects.Length == 1 ? projects[0] : projects[index]),
                        Path.GetFullPath(test),
                        configuration,
                        tfm
                    ))
            ),
        ];
    }
}
