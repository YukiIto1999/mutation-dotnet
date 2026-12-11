using Microsoft.Build.Framework;
using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

internal static partial class BinlogCompilations
{
    /// <summary>成功した単体ビルドの実コンパイルからの対象選択</summary>
    /// <param name="path">通常の SDK が書いた binlog</param>
    /// <param name="projects">同じビルドに含まれる対象とテスト</param>
    /// <returns>配備先を確定できた組か選択できない理由</returns>
    internal static Result<SelectedCompilations, PipelineFailure> Select(string path, TargetProjects projects)
    {
        var selection = new SelectionLog();
        var reader = new BinLogReader
        {
            EventFilter = static record => record.RecordKind is BinaryLogRecordKind.ProjectEvaluationFinished or BinaryLogRecordKind.ProjectStarted
                or BinaryLogRecordKind.TaskStarted or BinaryLogRecordKind.TaskCommandLine or BinaryLogRecordKind.BuildFinished,
        };
        reader.OnException += error => selection.ReadError ??= error.Message;
        reader.RecoverableReadError += error => selection.ReadError ??= error.GetFormattedMessage();
        reader.AnyEventRaised += selection.Observe;
        reader.Replay(path);
        if (selection.ReadError is not null || reader.HasEncounteredTruncation || !selection.Succeeded)
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.CompilationUnresolved(projects.TestProjectPath, selection.ReadError ?? "成功した build の終端を確認できない"));
        }
        if (selection.Ambiguous)
        {
            var full = Read(path);
            return TargetSelection.Select(full.Compilations, full.Frameworks, projects);
        }
        return TargetSelection.Select(selection.Compilations, selection.EvaluatedFrameworks, projects);
    }

    /// <summary>一つのビルドが評価した framework と実行した Csc の対応</summary>
    private sealed class SelectionLog
    {
        private readonly Dictionary<int, (string File, Dictionary<string, string> Properties)> evaluations = [];
        private readonly Dictionary<(int Node, int Project), (int Evaluation, string File)> projects = [];
        private readonly HashSet<(int Node, int Project, int Target, int Task)> compilers = [];
        public Dictionary<string, IReadOnlySet<string>> EvaluatedFrameworks { get; } = new(RecordedBuild.Paths);
        public List<RecordedCompilation> Compilations { get; } = [];
        public string? ReadError { get; set; }
        public bool Succeeded { get; private set; }
        public bool Ambiguous { get; private set; }

        public void Observe(object sender, BuildEventArgs args)
        {
            if (args is BuildFinishedEventArgs finished)
            {
                Succeeded = finished.Succeeded;
                return;
            }
            if (Ambiguous) return;
            if (args.BuildEventContext is not { } context)
            {
                Ambiguous = true;
                return;
            }
            var projectId = (context.NodeId, context.ProjectContextId);
            var task = (context.NodeId, context.ProjectContextId, context.TargetId, context.TaskId);
            switch (args)
            {
                case ProjectEvaluationFinishedEventArgs evaluation:
                    AddEvaluation(context.EvaluationId, evaluation);
                    break;
                case ProjectStartedEventArgs project:
                    Ambiguous = string.IsNullOrEmpty(project.ProjectFile) || !projects.TryAdd(projectId, (context.EvaluationId, project.ProjectFile));
                    break;
                case TaskStartedEventArgs { TaskName: "Csc" }:
                    Ambiguous = !compilers.Add(task);
                    break;
                case TaskCommandLineEventArgs command when compilers.Remove(task):
                    if (command.TaskName != "Csc" || !projects.TryGetValue(projectId, out var p) || !evaluations.TryGetValue(p.Evaluation, out var e) || !RecordedBuild.Paths.Equals(e.File, p.File))
                    {
                        Ambiguous = true;
                    }
                    else if (!string.IsNullOrEmpty(command.CommandLine) && CapturedCompilations.IsOrdinaryCompiler(e.Properties) && ParseInvocation(p.File, command.CommandLine) is { } parsed)
                    {
                        Compilations.Add(Record(parsed.Invocation, e.Properties));
                    }
                    break;
                case TaskCommandLineEventArgs { TaskName: "Csc" }:
                    Ambiguous = true;
                    break;
            }
        }

        private void AddEvaluation(int id, ProjectEvaluationFinishedEventArgs evaluation)
        {
            if (evaluation.ProjectFile is not { } file || !Path.IsPathFullyQualified(file) || evaluation.Properties is not IEnumerable<KeyValuePair<string, string>> pairs)
            {
                Ambiguous = true;
                return;
            }
            var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in pairs)
            {
                if (SelectedPropertyNames.Contains(name) && !properties.TryAdd(name, value))
                {
                    Ambiguous = true;
                    return;
                }
            }
            if (!evaluations.TryAdd(id, (file, properties)))
            {
                Ambiguous = true;
                return;
            }
            var full = Path.GetFullPath(file);
            if (!EvaluatedFrameworks.TryGetValue(full, out var declared))
            {
                declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                EvaluatedFrameworks.Add(full, declared);
            }
            ((HashSet<string>)declared).UnionWith(DeclaredFrameworks(properties));
        }

        private static readonly HashSet<string> SelectedPropertyNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "TargetFramework", "TargetFrameworks", "TargetFrameworkVersion", "TargetPath", "TargetRefPath", "IsTestingPlatformApplication", "IsTestProject", "DesignTimeBuild", "SkipCompilerExecution",
        };
    }
}
