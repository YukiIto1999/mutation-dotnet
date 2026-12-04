using Mutation.Composition;
using Mutation.Domain;

namespace Mutation.Cli.Commands;

public static partial class RunCommand
{
    /// <summary>--solution か --project と --test-project からの、対象とテスト project の並び</summary>
    /// <param name="project">--project の値</param>
    /// <param name="testProject">--test-project の値</param>
    /// <param name="solution">--solution の値</param>
    /// <returns>同じ位置で組になる対象とテスト project の列か、組を作れない理由</returns>
    private static async Task<(string[] Projects, string[] Tests, string? Error)> PairsAsync(string[]? project, string[]? testProject, string? solution)
    {
        if (solution is null)
        {
            return (project ?? [], testProject ?? [], null);
        }

        if (project is { Length: > 0 } || testProject is { Length: > 0 })
        {
            return ([], [], "--solution は --project・--test-project と併用できません。");
        }

        var (pairs, error) = await BuildCore.SolutionTargetsAsync(solution, CancellationToken.None).ConfigureAwait(false);
        return error is not null ? ([], [], error) : ([.. pairs.Select(pair => pair.Project)], [.. pairs.Select(pair => pair.TestProject)], null);
    }

    /// <summary>一つの対象と複数 suite、または一対一の対象と suite を、選ばれた各 framework で検査する指定</summary>
    private static TargetProjects[] Targets(string[] projects, string[] tests, string configuration, string[] frameworks)
    {
        string?[] selected = frameworks.Length == 0 ? new string?[1] : frameworks;
        return
        [
            .. tests.SelectMany((test, index) => selected.Select(tfm =>
                new TargetProjects(Path.GetFullPath(projects.Length == 1 ? projects[0] : projects[index]), Path.GetFullPath(test), configuration, tfm))),
        ];
    }
}
