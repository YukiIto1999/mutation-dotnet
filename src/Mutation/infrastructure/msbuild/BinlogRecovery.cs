using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Application;
using Mutation.Domain;
using StructuredTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Msbuild;

internal static partial class BinlogCompilations
{
    /// <summary>compile が省略された評価の照合後も記録を得られなかった instance</summary>
    private static Dictionary<(int Evaluation, string Project), ProjectRefresh?>? RecoverSkipped(
        Build build, string store, EvaluatedProperties properties,
        HashSet<(int Evaluation, string Project)> compiled, List<RecordedCompilation> compilations
    )
    {
        Dictionary<(int Evaluation, string Project), ProjectRefresh?>? missing = null;
        build.VisitAllChildren<Project>(project =>
        {
            var key = (project.EvaluationId, project.ProjectFile);
            if (compiled.Contains(key) || project.FindTarget("CoreCompile") is not { } target)
            {
                return;
            }
            if (CapturedCompilations.Recover(build, project, target, store, out var refresh) is { } recovered)
            {
                compiled.Add(key);
                missing?.Remove(key);
                compilations.Add(Record(project, recovered, properties));
            }
            else
            {
                (missing ??= [])[key] = refresh;
            }
        });
        return missing;
    }

    /// <summary>要求した SDK 評価に属する実 compiler の記録だけによる欠落の解消</summary>
    private static void ConfirmCompile(
        List<ProjectRefresh> pending, Project project, StructuredTask task, string? compiler,
        CscInvocation invocation, Dictionary<string, string> properties
    )
    {
        if (task.GetNearestParent<Target>() is not { Name: "CoreCompile", Succeeded: true } target
            || !properties.TryGetValue("NetCoreRoot", out var sdk) || !CompilerCaptures.IsUnderSdk(target.SourceFilePath, sdk)
            || !CompilerCaptures.IsUnderSdk(compiler, sdk) || project.GlobalProperties is not { } globals || !File.Exists(invocation.OutputPath))
        {
            return;
        }

        var framework = FrameworkOf(properties);
        pending.RemoveAll(instance => instance.ProjectFile == invocation.ProjectFile && instance.TargetFramework == framework
            && globals.Count == instance.GlobalProperties.Count
            && globals.All(pair => instance.GlobalProperties.TryGetValue(pair.Key, out var value) && pair.Value == value));
    }
}
