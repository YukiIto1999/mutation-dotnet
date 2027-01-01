using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>solution の C# project からテスト project とそれが直接参照する solution 内の非テスト project の組を求めるクラス</summary>
/// <remarks>
/// テスト project は MSBuild の評価で `IsTestProject` か `IsTestingPlatformApplication` が true の project
/// test SDK の package が設定する property を読むために先に行う solution の restore
/// </remarks>
internal static class SolutionTargets
{
    /// <summary>solution のテスト project とそれが参照する対象の組の解決</summary>
    /// <param name="solution">`.sln` か `.slnx` の path</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="frameworks">
    /// 検査する target framework の指定
    /// 空ならテスト project が一つだけ持つ target framework
    /// </param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>対象の列か解決できない理由</returns>
    public static async Task<Result<IReadOnlyList<TargetProjects>, PipelineFailure>> ResolveAsync(
        string solution,
        string configuration,
        IReadOnlyList<string> frameworks,
        CancellationToken cancellation
    )
    {
        var path = Path.GetFullPath(solution);
        var directory = Path.GetDirectoryName(path)!;
        var listed = await ChildProcesses
            .RunDotnetAsync(
                ["sln", path, "list"],
                directory,
                RunLimits.None,
                cancellation,
                keep: IsProject
            )
            .ConfigureAwait(false);
        if (Failure(path, "dotnet sln list", listed) is { } unlisted)
        {
            return Result.Failed(unlisted);
        }

        if (
            await RestoreFailureAsync(path, directory, configuration, cancellation)
                .ConfigureAwait(false) is
            { } unrestored
        )
        {
            return Result.Failed(unrestored);
        }

        string[] projects =
        [
            .. (listed.Kept ?? []).Select(line => Path.GetFullPath(line.Trim(), directory)),
        ];
        if (
            (
                await EvaluateAsync(projects, configuration, cancellation).ConfigureAwait(false)
            ).IsFailed(out var unevaluated, out var evaluated)
        )
        {
            return unevaluated;
        }

        var selected = Targets(evaluated, configuration, frameworks);
        return selected.IsFailed(out _, out var targets) || targets.Count > 0
            ? selected
            : Result.Failed<PipelineFailure>(
                new PipelineFailure.SolutionUnresolved(
                    path,
                    "テスト project が参照する solution 内の非テスト project が無い"
                )
            );
    }

    /// <summary>test SDK の package が設定する property を評価で読めるようにする solution の restore</summary>
    /// <param name="solution">solution の絶対 path</param>
    /// <param name="directory">solution の directory</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>restore が成功しなかった理由(成功していれば不在)</returns>
    private static async Task<PipelineFailure?> RestoreFailureAsync(
        string solution,
        string directory,
        string configuration,
        CancellationToken cancellation
    )
    {
        string[] restore =
        [
            "restore",
            solution,
            $"-p:Configuration={configuration}",
            "--nologo",
            "-v:q",
        ];
        return Failure(
            solution,
            "dotnet restore",
            await ChildProcesses
                .RunDotnetAsync(restore, directory, RunLimits.None, cancellation)
                .ConfigureAwait(false)
        );
    }

    /// <summary>テスト project の判定と参照先の選択に要る property を全ての project で評価する処理</summary>
    /// <param name="projects">solution の C# project の絶対 path</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>project の順の評価か評価できない project があればその理由</returns>
    private static async Task<
        Result<IReadOnlyList<EvaluatedProject>, PipelineFailure>
    > EvaluateAsync(string[] projects, string configuration, CancellationToken cancellation)
    {
        var answers = await new ProjectQuery(
            configuration,
            "ProjectReference",
            "IsTestProject",
            "IsTestingPlatformApplication"
        )
            .EvaluateAsync(projects, cancellation)
            .ConfigureAwait(false);
        var evaluated = new List<EvaluatedProject>(projects.Length);
        foreach (var (project, answer) in projects.Zip(answers))
        {
            if (answer.IsFailed(out var unevaluated, out var evaluations))
            {
                return unevaluated;
            }

            evaluated.Add(new EvaluatedProject(project, evaluations));
        }

        return Result.Succeeded<IReadOnlyList<EvaluatedProject>>(evaluated);
    }

    /// <summary>評価した project からの対象の選択</summary>
    /// <param name="projects">solution の全ての project の評価</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="frameworks">
    /// 検査する target framework の指定
    /// 空ならテスト project が一つだけ持つ target framework
    /// </param>
    /// <returns>
    /// テスト project とその参照先である solution 内の非テスト project の組
    /// 参照先は検査する target framework の評価で直接参照するものに限定
    /// 検査する target framework を決められないテスト project があればその理由
    /// </returns>
    internal static Result<IReadOnlyList<TargetProjects>, PipelineFailure> Targets(
        IReadOnlyList<EvaluatedProject> projects,
        string configuration,
        IReadOnlyList<string> frameworks
    )
    {
        var production = projects
            .Where(project => !project.IsTest)
            .Select(project => project.Path)
            .ToHashSet(StringComparer.Ordinal);
        var targets = new List<TargetProjects>();
        foreach (var test in projects.Where(project => project.IsTest))
        {
            (string Framework, string[] Production)[] referenced =
            [
                .. test.Evaluations.Select(evaluation =>
                    (
                        evaluation.TargetFramework,
                        evaluation.ReferencedProjects.Where(production.Contains).ToArray()
                    )
                ),
            ];
            if (Array.TrueForAll(referenced, one => one.Production.Length == 0))
            {
                continue;
            }

            var chosen = Array.FindAll(
                referenced,
                one =>
                    frameworks.Count == 0
                    || frameworks.Contains(one.Framework, StringComparer.OrdinalIgnoreCase)
            );
            if (chosen.Length == 0 || (frameworks.Count == 0 && chosen.Length > 1))
            {
                string[] available =
                [
                    .. referenced.Select(one => one.Framework).Where(name => name.Length > 0),
                ];
                return Result.Failed<PipelineFailure>(
                    new PipelineFailure.TargetFrameworkUnresolved(
                        test.Path,
                        Requested(frameworks),
                        available
                    )
                );
            }

            targets.AddRange(
                chosen.SelectMany(one =>
                    one.Production.Select(project => new TargetProjects(
                        project,
                        test.Path,
                        configuration,
                        frameworks.Count == 0 ? null : one.Framework
                    ))
                )
            );
        }

        return Result.Succeeded<IReadOnlyList<TargetProjects>>(targets);
    }

    /// <summary>target framework の指定の書き戻し(指定が無ければ不在)</summary>
    private static string? Requested(IReadOnlyList<string> frameworks) =>
        frameworks.Count == 0 ? null : string.Join(',', frameworks);

    /// <summary>`dotnet sln list` の出力行が C# project の path の行かどうかの判定</summary>
    private static bool IsProject(string line) =>
        line.AsSpan().TrimEnd().EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    /// <summary>solution への command が成功しなかった理由(成功していれば不在)</summary>
    private static PipelineFailure? Failure(string solution, string command, ChildExit exit) =>
        exit switch
        {
            { Cancelled: true } => new PipelineFailure.Interrupted(),
            { ExitCode: 0 } => null,
            _ => new PipelineFailure.SolutionUnresolved(
                solution,
                $"{command} が失敗した: {exit.StartFailure ?? exit.OutputTail}"
            ),
        };
}
