using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using CompilerTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Reference;

/// <summary>csc の後で中間の assembly を書き換えうる task の検出</summary>
/// <remarks>
/// project の csc より後に始まった task のうち読むか写すだけと知られた task 以外が中間の assembly の path を受け取れば IL の書き換えや署名の疑い
/// 疑いのある project の出力は csc が書く assembly と一致するとは限らないもの
/// </remarks>
internal sealed class AssemblyRewrites
{
    /// <summary>assembly を読むだけか写すだけで書き換えない task の名前</summary>
    private static readonly HashSet<string> ReadingTasks = new(StringComparer.OrdinalIgnoreCase)
    {
        "Copy",
        "CopyRefAssembly",
        "CreateAppHost",
        "Touch",
        "Message",
        "WriteLinesToFile",
        "ReadLinesFromFile",
        "FindUnderPath",
        "AssignTargetPath",
        "ConvertToAbsolutePath",
        "RemoveDuplicates",
        "CombinePath",
        "CreateItem",
        "CreateProperty",
        "MSBuild",
        "CallTarget",
        "GetFileHash",
        "Hash",
        "Delete",
        "MakeDir",
        "GenerateDepsFile",
        "GenerateRuntimeConfigurationFiles",
        "GetAssemblyIdentity",
        "ResolvePackageFileConflicts",
        "GetReferenceAssemblyPaths",
        "FindAppConfigFile",
        "AssignCulture",
        "Warning",
        "Error",
    };

    /// <summary>書き換えないと知られた task 以外の全ての task(project の絶対 path ごと)</summary>
    private readonly ILookup<string, CompilerTask> tasks;

    /// <summary>build の記録からの構築</summary>
    /// <param name="build">対象を compile した build の記録</param>
    internal AssemblyRewrites(Build build)
    {
        var found = new List<(string Project, CompilerTask Task)>();
        build.VisitAllChildren<CompilerTask>(task =>
        {
            if (
                !ReadingTasks.Contains(task.Name)
                && task.GetNearestParent<Project>() is { ProjectFile: { } project }
            )
            {
                found.Add((Path.GetFullPath(project), task));
            }
        });
        tasks = found.ToLookup(pair => pair.Project, pair => pair.Task, RecordedBuild.Paths);
    }

    /// <summary>csc が書いた中間の assembly を後から書き換えうる task の表示</summary>
    /// <param name="invocation">記録された csc の呼出し</param>
    /// <returns>書き換えの疑い・判定できない理由のいずれか(疑いが無ければ不在)</returns>
    internal string? Suspect(CscInvocation invocation)
    {
        var project = tasks[invocation.ProjectFile];
        if (
            project.LastOrDefault(task =>
                CscCommandLine.Parse(task) is { } found
                && RecordedBuild.Paths.Equals(found.Invocation.OutputPath, invocation.OutputPath)
            )
            is not { } compile
        )
        {
            return "binlog に csc の記録が無い";
        }

        var output = invocation.OutputPath;
        var relative = Path.GetRelativePath(Path.GetDirectoryName(invocation.ProjectFile)!, output);
        return
            project.FirstOrDefault(task =>
                task != compile
                && task.StartTime >= compile.EndTime
                && Receives(task, output, relative)
            )
                is { } suspect
            ? $"csc の後の task {suspect.Name} ({suspect.GetNearestParent<Target>()?.Name}) が中間の assembly を受け取る"
            : null;
    }

    /// <summary>task の引数か出力の記録が中間の assembly の path を含むかの判定</summary>
    private static bool Receives(CompilerTask task, string output, string relative)
    {
        var found = false;
        task.VisitAllChildren<BaseNode>(node =>
        {
            var text = node switch
            {
                NameValueNode pair => pair.Value,
                Item item => item.Text,
                TextNode message => message.Text,
                _ => null,
            };
            found |=
                text is not null
                && (
                    text.Contains(output, StringComparison.Ordinal)
                    || text.Contains(relative, StringComparison.Ordinal)
                );
        });
        return found;
    }
}
