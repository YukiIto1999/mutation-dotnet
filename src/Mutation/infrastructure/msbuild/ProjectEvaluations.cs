using System.Text.Json;
using Mutation.Application;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>`dotnet msbuild -getItem:Compile` による、build しない project の Compile item の評価</summary>
/// <remarks>
/// restore せずに評価するので、restore の生成物が足す item は現れない。
/// target framework を複数持つ project は外側の評価で条件付きの item が決まらないので、target framework ごとに評価し直して和を取る
/// </remarks>
public sealed class ProjectEvaluations : IProjectEvaluations
{
    /// <summary>project の評価を同時に走らせる上限</summary>
    private static readonly int Parallelism = Math.Max(1, Environment.ProcessorCount / 2);

    /// <inheritdoc />
    public async Task<IReadOnlyList<IReadOnlyList<string>?>> CompileItemsAsync(
        IReadOnlyList<string> projects,
        string configuration,
        CancellationToken cancellation
    )
    {
        using var gate = new SemaphoreSlim(Parallelism);
        return await Task.WhenAll(projects.Select(project => EvaluateAsync(project, configuration, gate, cancellation))).ConfigureAwait(false);
    }

    /// <summary>project 一件の Compile item。評価できなければ不在</summary>
    private static async Task<IReadOnlyList<string>?> EvaluateAsync(string project, string configuration, SemaphoreSlim gate, CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var outer = await QueryAsync(project, configuration, null, cancellation).ConfigureAwait(false);
            if (outer is not { Frameworks: [_, _, ..] frameworks })
            {
                return outer?.Items;
            }

            var union = new HashSet<string>(StringComparer.Ordinal);
            foreach (var framework in frameworks)
            {
                if (await QueryAsync(project, configuration, framework, cancellation).ConfigureAwait(false) is not { } inner)
                {
                    return null;
                }

                union.UnionWith(inner.Items);
            }

            return [.. union];
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>MSBuild の Compile item と target framework の問い合わせ。評価できなければ不在</summary>
    private static async Task<Evaluation?> QueryAsync(string project, string configuration, string? framework, CancellationToken cancellation)
    {
        string[] arguments =
        [
            "msbuild", project, "-nologo", $"-p:Configuration={configuration}", "-getProperty:TargetFrameworks", "-getItem:Compile",
            .. framework is null ? Array.Empty<string>() : [$"-p:TargetFramework={framework}"],
        ];
        var queried = await SolutionTargets.DotnetAsync(arguments, Path.GetDirectoryName(project)!, cancellation).ConfigureAwait(false);
        if (queried.Code != 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(queried.Output);
            var frameworks = (document.RootElement.GetProperty("Properties").GetProperty("TargetFrameworks").GetString() ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string[] items = document.RootElement.GetProperty("Items").TryGetProperty("Compile", out var compile)
                ? [.. compile.EnumerateArray().Select(item => Path.GetFullPath(item.GetProperty("FullPath").GetString()!))]
                : [];
            return new Evaluation(items, frameworks);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>評価一回の結果</summary>
    /// <param name="Items">Compile item の絶対 path</param>
    /// <param name="Frameworks">TargetFrameworks に並べた target framework</param>
    private sealed record Evaluation(IReadOnlyList<string> Items, IReadOnlyList<string> Frameworks);
}
