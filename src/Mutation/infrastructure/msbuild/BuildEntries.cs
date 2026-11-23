using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>指定したテスト project と target framework を build する入口の生成</summary>
internal static class BuildEntries
{
    /// <summary>framework 指定のある走行の traversal project の生成</summary>
    /// <remarks>restore では project 本来の対象を残し compile の入口だけを絞る。要求が宣言されていなければその組を build せず、評価記録から対象単位の失敗にする</remarks>
    public static async Task<Result<string, PipelineFailure>> WriteAsync(IReadOnlyList<TargetProjects> projects, string workDirectory)
    {
        var restore = new List<XElement>();
        var build = new List<XElement>();
        foreach (var project in projects.GroupBy(p => p.TestProjectPath, StringComparer.Ordinal))
        {
            var path = EscapeItem(project.Key);
            restore.Add(new XElement("RestoreProject", new XAttribute("Include", path)));
            if (project.Any(p => p.TargetFramework is null))
            {
                build.Add(new XElement("BuildProject", new XAttribute("Include", path)));
                continue;
            }

            var frameworks = await FrameworksAsync(project.Key, projects[0].Configuration).ConfigureAwait(false);
            if (frameworks is null)
            {
                return Result.Failed<PipelineFailure>(new PipelineFailure.BuildFailed(
                    $"{project.Key} の評価から TargetFramework または TargetFrameworks を読み取れない"
                ));
            }

            AddBuildItems(build, path, project, frameworks);
        }

        var entry = new XElement(
            "Project",
            new XAttribute("DefaultTargets", "Build"),
            new XElement("ItemGroup", restore, build),
            Target("Restore", "@(RestoreProject)"),
            Target("Build", "@(BuildProject)"),
            Target("Rebuild", "@(BuildProject)")
        );
        var file = Path.Combine(workDirectory, "build-targets.proj");
        await File.WriteAllTextAsync(file, entry.ToString()).ConfigureAwait(false);
        return Result.Succeeded(file);
    }

    /// <summary>要求した framework を project の綴りで渡す build item の生成</summary>
    private static void AddBuildItems(
        List<XElement> items,
        string path,
        IEnumerable<TargetProjects> project,
        string[] frameworks
    )
    {
        var requested = project.Select(p => p.TargetFramework).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var framework in requested)
        {
            var match = Array.Find(frameworks, value => string.Equals(value, framework, StringComparison.OrdinalIgnoreCase));
            if (match is not null && FrameworkNames.IsValid(match))
            {
                items.Add(new XElement(
                    "BuildProject",
                    new XAttribute("Include", path),
                    new XElement("AdditionalProperties", $"TargetFramework={match}")
                ));
            }
        }
    }

    /// <summary>framework を上書きしない project 評価からの宣言の取得。取得に失敗した場合は不在</summary>
    private static async Task<string[]?> FrameworksAsync(string project, string configuration)
    {
        var start = new ProcessStartInfo
        {
            FileName = DotnetHost.Resolve(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "msbuild", project, "-nologo", $"-p:Configuration={configuration}", "-getProperty:TargetFramework,TargetFrameworks" })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        return process.ExitCode == 0 ? ReadFrameworks(await stdout.ConfigureAwait(false)) : null;
    }

    /// <summary>評価の JSON が示す framework の列</summary>
    private static string[]? ReadFrameworks(string output)
    {
        try
        {
            using var json = JsonDocument.Parse(output);
            var properties = json.RootElement.GetProperty("Properties");
            var single = properties.GetProperty("TargetFramework").GetString();
            var multiple = properties.GetProperty("TargetFrameworks").GetString();
            if (!string.IsNullOrWhiteSpace(multiple))
            {
                return multiple.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }

            return string.IsNullOrWhiteSpace(single) ? null : [single.Trim()];
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>専用の対象を各テスト project に委譲する traversal target</summary>
    private static XElement Target(string name, string projects) =>
        new(
            "Target",
            new XAttribute("Name", name),
            new XElement("MSBuild", new XAttribute("Projects", projects), new XAttribute("Targets", name))
        );

    /// <summary>MSBuild item 内での path のリテラル化</summary>
    private static string EscapeItem(string path) => path
        .Replace("%", "%25", StringComparison.Ordinal)
        .Replace("$", "%24", StringComparison.Ordinal)
        .Replace("@", "%40", StringComparison.Ordinal)
        .Replace("'", "%27", StringComparison.Ordinal)
        .Replace(";", "%3B", StringComparison.Ordinal)
        .Replace("*", "%2A", StringComparison.Ordinal)
        .Replace("?", "%3F", StringComparison.Ordinal);
}
