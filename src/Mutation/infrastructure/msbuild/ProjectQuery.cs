using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>`dotnet msbuild -getProperty -getItem` による project を build しない評価</summary>
/// <remarks>
/// target framework を並べた project が返すのは並べた target framework ごとの内側の評価
/// 外側の評価は返却対象外
/// </remarks>
/// <param name="configuration">評価の構成</param>
/// <param name="itemType">読む item の種類</param>
/// <param name="properties">target framework のほかに読む property の名前</param>
internal sealed class ProjectQuery(
    string configuration,
    string itemType,
    params IReadOnlyList<string> properties
)
{
    /// <summary>MSBuild の process を同時に走らせる上限</summary>
    private static readonly int Parallelism = Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>project ごとの評価</summary>
    /// <param name="projects">project file の絶対 path の列</param>
    /// <param name="cancellation">評価を中断する要求</param>
    /// <returns>
    /// 入力と同じ順に並ぶ結果の列
    /// 各入力の結果は target framework ごとの評価の列か評価できなかった理由
    /// </returns>
    public async Task<
        IReadOnlyList<Result<IReadOnlyList<ProjectEvaluation>, PipelineFailure>>
    > EvaluateAsync(IReadOnlyList<string> projects, CancellationToken cancellation)
    {
        using var gate = new SemaphoreSlim(Parallelism);
        return await Task.WhenAll(
                projects.Select(project => EvaluateAsync(project, gate, cancellation))
            )
            .ConfigureAwait(false);
    }

    /// <summary>project 一件の target framework ごとの評価</summary>
    private async Task<Result<IReadOnlyList<ProjectEvaluation>, PipelineFailure>> EvaluateAsync(
        string project,
        SemaphoreSlim gate,
        CancellationToken cancellation
    )
    {
        var outer = await QueryAsync(project, null, gate, cancellation).ConfigureAwait(false);
        if (outer.IsFailed(out var failure, out var evaluated))
        {
            return failure;
        }

        if (evaluated.Inner is not { Count: > 0 } frameworks)
        {
            return Result.Succeeded<IReadOnlyList<ProjectEvaluation>>([evaluated]);
        }

        var inner = new List<ProjectEvaluation>(frameworks.Count);
        foreach (
            var queried in await Task.WhenAll(
                    frameworks.Select(framework =>
                        QueryAsync(project, framework, gate, cancellation)
                    )
                )
                .ConfigureAwait(false)
        )
        {
            if (queried.IsFailed(out var innerFailure, out var one))
            {
                return innerFailure;
            }

            inner.Add(one);
        }

        return Result.Succeeded<IReadOnlyList<ProjectEvaluation>>(inner);
    }

    /// <summary>MSBuild への一回の問い合わせ</summary>
    /// <remarks>
    /// 答えの受け取りは標準出力でなく file
    /// 標準出力には MSBuild の警告も混在
    /// 引数が他の利用者にも見えるため file の差し替え防止策として利用者だけが開ける directory に配置
    /// </remarks>
    private async Task<Result<ProjectEvaluation, PipelineFailure>> QueryAsync(
        string project,
        string? framework,
        SemaphoreSlim gate,
        CancellationToken cancellation
    )
    {
        var scratch = Directory.CreateTempSubdirectory("mutation-evaluation-");
        var answer = Path.Combine(scratch.FullName, "answer.json");
        string[] arguments =
        [
            "msbuild",
            project,
            "-nologo",
            $"-p:Configuration={configuration}",
            .. framework is null ? Array.Empty<string>() : [$"-p:TargetFramework={framework}"],
            "-getProperty:TargetFramework",
            "-getProperty:TargetFrameworks",
            .. properties.Select(property => $"-getProperty:{property}"),
            $"-getItem:{itemType}",
            $"-getResultOutputFile:{answer}",
        ];
        // 取り消しは起動した process の側で受けるのでここでは待ちの打ち切りなし
        await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var exit = await ChildProcesses
                .RunDotnetAsync(
                    arguments,
                    Path.GetDirectoryName(project)!,
                    RunLimits.None,
                    cancellation
                )
                .ConfigureAwait(false);
            return exit switch
            {
                { Cancelled: true } => Result.Failed<PipelineFailure>(
                    new PipelineFailure.Interrupted()
                ),
                { ExitCode: 0 } => Result.Succeeded(
                    new ProjectEvaluation(
                        JsonElement.Parse(
                            await File.ReadAllBytesAsync(answer, CancellationToken.None)
                                .ConfigureAwait(false)
                        ),
                        itemType
                    )
                ),
                _ => Result.Failed<PipelineFailure>(
                    new PipelineFailure.ProjectUnevaluated(
                        project,
                        exit.StartFailure ?? exit.OutputTail
                    )
                ),
            };
        }
        finally
        {
            gate.Release();
            scratch.Delete(recursive: true);
        }
    }
}
