using Mutation.Application;
using System.Xml.Linq;
using Mutation.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>指定したテスト project と target framework を build する入口の生成</summary>
internal static class BuildEntries
{
    /// <summary>framework 指定のある走行の traversal project の生成</summary>
    /// <param name="projects">検査対象のテスト project と要求した framework の組</param>
    /// <param name="workDirectory">traversal project の置き場</param>
    /// <returns>生成した traversal project の path</returns>
    public static async Task<string> WriteAsync(IReadOnlyList<TargetProjects> projects, string workDirectory)
    {
        var restore = new List<XElement>();
        var build = new List<XElement>();
        var select = new XElement("Target", new XAttribute("Name", "SelectFrameworks"));
        foreach (var project in projects.GroupBy(p => p.TestProjectPath, StringComparer.Ordinal))
        {
            var path = EscapeItem(project.Key);
            restore.Add(new XElement("RestoreProject", new XAttribute("Include", path)));
            if (project.Any(p => p.TargetFramework is null))
            {
                build.Add(new XElement("BuildProject", new XAttribute("Include", path)));
                continue;
            }

            AddFrameworkSelection(select, path, restore.Count, project);
        }

        var entry = new XElement(
            "Project",
            new XAttribute("DefaultTargets", "Build"),
            new XElement("ItemGroup", restore, build),
            select,
            Target("Restore", "@(RestoreProject)"),
            Target("Build", "@(BuildProject)", "SelectFrameworks"),
            Target("Rebuild", "@(BuildProject)", "SelectFrameworks")
        );
        var file = Path.Combine(workDirectory, "build-targets.proj");
        await File.WriteAllTextAsync(file, entry.ToString()).ConfigureAwait(false);
        return file;
    }

    /// <summary>最初の build が評価した instance だけを SDK の Clean に渡す入口の生成</summary>
    public static async Task<string> WriteCleanAsync(IReadOnlyList<ProjectRefresh> refresh, string workDirectory)
    {
        var clean = new XElement("Target", new XAttribute("Name", "Clean"));
        foreach (var instance in refresh)
        {
            var task = new XElement("MSBuild",
                new XAttribute("Projects", EscapeItem(instance.ProjectFile)),
                new XAttribute("Targets", "Clean"),
                new XAttribute("Properties", string.Join(';', instance.GlobalProperties.Select(pair => $"{pair.Key}={pair.Value}"))));
            clean.Add(task);
        }
        var entry = new XElement("Project", new XAttribute("DefaultTargets", "Clean"), clean);
        var file = Path.Combine(workDirectory, "refresh-projects.proj");
        await File.WriteAllTextAsync(file, entry.ToString()).ConfigureAwait(false);
        return file;
    }

    /// <summary>SDK が返す framework のうち要求に一致するものに限った build 入口の選択</summary>
    /// <param name="select">build 時に入口を選ぶ target</param>
    /// <param name="path">MSBuild の item 用に escape したテスト project の path</param>
    /// <param name="index">別のテスト project の応答と区別する番号</param>
    /// <param name="projects">同じテスト project への要求</param>
    private static void AddFrameworkSelection(XElement select, string path, int index, IEnumerable<TargetProjects> projects)
    {
        var response = $"FrameworkInfo{index}";
        var declared = $"DeclaredFramework{index}";
        var selected = $"SelectedFramework{index}";
        select.Add(new XElement("MSBuild",
            new XAttribute("Projects", path),
            new XAttribute("Targets", "GetTargetFrameworks"),
            new XElement("Output", new XAttribute("TaskParameter", "TargetOutputs"), new XAttribute("ItemName", response))
        ));
        var items = new XElement("ItemGroup",
            new XElement(declared, new XAttribute("Include", $"%({response}.TargetFrameworks)"))
        );
        foreach (var framework in projects.Select(p => p.TargetFramework).OfType<string>().Where(FrameworkNames.IsValid).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            items.Add(new XElement(selected,
                new XAttribute("Include", $"@({declared}->WithMetadataValue('Identity', '{framework}')->Distinct())")
            ));
        }
        items.Add(new XElement("BuildProject", new XAttribute("Include", path),
            new XAttribute("Condition", $"'%({selected}.Identity)' != ''"),
            new XElement("AdditionalProperties",
                new XAttribute("Condition", $"'@({declared}->Count())' != '1'"),
                $"TargetFramework=%({selected}.Identity)")
        ));
        select.Add(items, new XElement("Error",
            new XAttribute("Condition", $"'@({declared})' == ''"),
            new XAttribute("Text", $"{path} の評価から target framework を読み取れない")
        ));
    }

    /// <summary>専用の対象を各テスト project に委譲する traversal target</summary>
    /// <param name="name">各 project に委譲する target の名前</param>
    /// <param name="projects">委譲先の project を持つ item 式</param>
    /// <param name="dependsOn">委譲前に入口を選ぶ target の名前</param>
    /// <returns>委譲する target の定義</returns>
    private static XElement Target(string name, string projects, string? dependsOn = null) =>
        new(
            "Target",
            new XAttribute("Name", name),
            dependsOn is null ? null : new XAttribute("DependsOnTargets", dependsOn),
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
