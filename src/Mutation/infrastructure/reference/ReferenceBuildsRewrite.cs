using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using CompilerTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Reference;

public sealed partial class ReferenceBuilds
{
    /// <summary>対象の assembly を読むだけか写すだけで、書き換えない task の名前</summary>
    /// <remarks>ここに無い task が csc の後で中間の assembly の path を受け取れば、書き換えの疑いとする</remarks>
    private static readonly HashSet<string> ReadingTasks = new(StringComparer.OrdinalIgnoreCase)
    {
        "Copy", "CopyRefAssembly", "Touch", "Message", "WriteLinesToFile", "ReadLinesFromFile", "FindUnderPath", "AssignTargetPath",
        "ConvertToAbsolutePath", "RemoveDuplicates", "CombinePath", "CreateItem", "CreateProperty", "MSBuild", "CallTarget",
        "GetFileHash", "Hash", "Delete", "MakeDir", "GenerateDepsFile", "GenerateRuntimeConfigurationFiles", "GetAssemblyIdentity",
        "ResolvePackageFileConflicts", "GetReferenceAssemblyPaths", "FindAppConfigFile", "AssignCulture", "Warning", "Error",
    };

    /// <inheritdoc />
    public string? AssemblyRewrite(string binlogPath, CscInvocation sut)
    {
        if (ReferenceCompilerErrors.Read(binlogPath) is not { } build)
        {
            return "対象を compile した build の binlog を読めない";
        }

        var output = Path.GetFullPath(sut.OutputPath, Path.GetDirectoryName(sut.ProjectFile)!);
        var relative = Path.GetRelativePath(Path.GetDirectoryName(sut.ProjectFile)!, output);
        CompilerTask? compile = null;
        build.VisitAllChildren<CompilerTask>(task =>
        {
            if (task.Name == "Csc" && IsSubject(task, sut) && (compile is null || task.StartTime > compile.StartTime))
            {
                compile = task;
            }
        });
        if (compile is null)
        {
            return "binlog に対象の csc の記録が無い";
        }

        string? suspect = null;
        build.VisitAllChildren<CompilerTask>(task =>
        {
            if (suspect is null && task != compile && task.StartTime >= compile.EndTime && !ReadingTasks.Contains(task.Name)
                && IsSubject(task, sut) && Receives(task, output, relative))
            {
                suspect = $"csc の後の task {task.Name} ({task.GetNearestParent<Target>()?.Name}) が対象の中間 assembly を受け取る";
            }
        });
        return suspect;
    }

    /// <summary>task の引数か出力の記録が、対象の中間 assembly の path を含むか</summary>
    private static bool Receives(CompilerTask task, string output, string relative)
    {
        var found = false;
        task.VisitAllChildren<BaseNode>(node =>
        {
            var text = node switch
            {
                NameValueNode pair => pair.Value,
                TextNode item => item.Text,
                _ => null,
            };
            found |= text is not null && (text.Contains(output, StringComparison.Ordinal) || text.Contains(relative, StringComparison.Ordinal));
        });
        return found;
    }

    /// <summary>task が対象 project の build の中にあるか</summary>
    private static bool IsSubject(CompilerTask task, CscInvocation sut) =>
        task.GetNearestParent<Project>() is { } project
        && string.Equals(Path.GetFullPath(project.ProjectFile), Path.GetFullPath(sut.ProjectFile), StringComparison.Ordinal);
}
