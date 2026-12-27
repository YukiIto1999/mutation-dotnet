using System.Collections;
using Microsoft.Build.Framework;
using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>成功した build の binlog からの、compile と project の評価の読み取り</summary>
/// <remarks>
/// 数えるのは、CoreCompile の中で起動した csc だけである。satellite assembly や Razor の宣言を作る csc も同じ task を使うが、project の assembly を作らない
/// task は (node, project context, target) で target と project に、project は評価の id で評価に対応させる。対応が一つに決まらない記録からは何も選ばない
/// </remarks>
internal static class BinlogCompilations
{
    /// <summary>project の assembly を作る SDK の target の名前</summary>
    private const string CompileTarget = "CoreCompile";

    /// <summary>binlog に記録された全 project の compile と評価の読み取り</summary>
    /// <remarks>同じ project を target framework ごとに compile した記録を一つに畳まず、評価が示す target framework と出力を添えて全て残す</remarks>
    /// <param name="binlogPath">読み取る binlog の path</param>
    /// <returns>成功なら build の記録、読めないか成功した build の記録でなければその理由</returns>
    public static Result<RecordedBuild, PipelineFailure> Read(string binlogPath)
    {
        var log = new BuildLog();
        var problem = BinlogEvents.Replay(
            binlogPath,
            static record =>
                record.RecordKind
                    is BinaryLogRecordKind.ProjectEvaluationFinished
                        or BinaryLogRecordKind.ProjectStarted
                        or BinaryLogRecordKind.TargetStarted
                        or BinaryLogRecordKind.TaskCommandLine
                        or BinaryLogRecordKind.BuildFinished,
            log.Observe
        );
        problem ??= log.Problem;
        return problem is null
            ? log.Build()
            : Result.Failed<PipelineFailure>(
                new PipelineFailure.BuildRecordUnreadable(binlogPath, problem)
            );
    }

    /// <summary>一回の build の event と、その対応</summary>
    private sealed class BuildLog
    {
        /// <summary>対象の特定に使う property の名前</summary>
        private static readonly HashSet<string> PropertyNames = new(
            StringComparer.OrdinalIgnoreCase
        )
        {
            "TargetFramework",
            "TargetFrameworks",
            "TargetFrameworkVersion",
            "TargetPath",
            "TargetRefPath",
            "IsTestingPlatformApplication",
            "IsTestProject",
            "DesignTimeBuild",
            "SkipCompilerExecution",
        };

        /// <summary>評価の id ごとの評価</summary>
        private readonly Dictionary<int, Evaluation> evaluations = [];

        /// <summary>node と project context ごとの、build した評価と project</summary>
        private readonly Dictionary<
            (int Node, int Context),
            (int Evaluation, string? File)
        > projects = [];

        /// <summary>CoreCompile の実行</summary>
        private readonly HashSet<(int Node, int Context, int Target)> compileTargets = [];

        /// <summary>CoreCompile の中で起動した csc</summary>
        private readonly List<((int Node, int Context) Project, string CommandLine)> commands = [];

        /// <summary>build が終わったと記録した成否。終わりの記録が無ければ不在</summary>
        private bool? succeeded;

        /// <summary>記録同士の食い違い</summary>
        private string? conflict;

        /// <summary>この記録を build の事実として使えない理由。使えれば不在</summary>
        public string? Problem =>
            conflict
            ?? succeeded switch
            {
                null => "build の終わりの記録がない",
                false => "失敗した build の記録である",
                true => null,
            };

        /// <summary>event 一件の取り込み</summary>
        /// <param name="args">binlog に記録された event</param>
        public void Observe(BuildEventArgs args)
        {
            if (args is BuildFinishedEventArgs finished)
            {
                succeeded = finished.Succeeded;
                return;
            }
            if (args.BuildEventContext is not { } context)
            {
                return;
            }

            var project = (context.NodeId, context.ProjectContextId);
            switch (args)
            {
                case ProjectEvaluationFinishedEventArgs evaluated:
                    AddEvaluation(context.EvaluationId, evaluated);
                    break;
                case ProjectStartedEventArgs started:
                    var identity = (context.EvaluationId, started.ProjectFile);
                    if (!projects.TryAdd(project, identity) && projects[project] != identity)
                    {
                        conflict ??=
                            $"一つの project context に '{projects[project].File}' と '{started.ProjectFile}' が対応する";
                    }
                    break;
                case TargetStartedEventArgs { TargetName: CompileTarget }:
                    compileTargets.Add(
                        (context.NodeId, context.ProjectContextId, context.TargetId)
                    );
                    break;
                case TaskCommandLineEventArgs
                {
                    TaskName: "Csc",
                    CommandLine: { Length: > 0 } commandLine
                }
                    when compileTargets.Contains(
                        (context.NodeId, context.ProjectContextId, context.TargetId)
                    ):
                    commands.Add((project, commandLine));
                    break;
            }
        }

        /// <summary>取り込んだ event の対応から組み立てた build の記録</summary>
        /// <returns>成功なら build の記録、csc の起動を評価に対応させられなければ失敗</returns>
        public Result<RecordedBuild, PipelineFailure> Build()
        {
            var compilations = new List<RecordedCompilation>(commands.Count);
            foreach (var (project, commandLine) in commands)
            {
                if (
                    !projects.TryGetValue(project, out var started)
                    || !evaluations.TryGetValue(started.Evaluation, out var evaluation)
                    || !RecordedBuild.Paths.Equals(evaluation.File, started.File)
                )
                {
                    return Result.Failed<PipelineFailure>(
                        new PipelineFailure.CompilationUnresolved(
                            started.File ?? "",
                            $"csc の起動に対応する project の評価が記録されていない: {commandLine}"
                        )
                    );
                }
                if (
                    evaluation.RunsCompiler
                    && CscCommandLine.Parse(evaluation.File, commandLine) is { } command
                )
                {
                    compilations.Add(
                        evaluation.Compiled(command.Invocation) with
                        {
                            Compiler = command.Compiler,
                        }
                    );
                }
            }

            return Result.Succeeded(
                new RecordedBuild(
                    compilations,
                    ByProject(
                        static evaluation => evaluation.DeclaredFrameworks,
                        StringComparer.OrdinalIgnoreCase
                    ),
                    ByProject(static evaluation => evaluation.References, RecordedBuild.Paths)
                )
            );
        }

        /// <summary>同じ project の全評価にわたる値の和</summary>
        private Dictionary<string, IReadOnlySet<string>> ByProject(
            Func<Evaluation, IEnumerable<string>> values,
            StringComparer comparer
        ) =>
            evaluations
                .Values.GroupBy(evaluation => evaluation.File, RecordedBuild.Paths)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlySet<string>)group.SelectMany(values).ToHashSet(comparer),
                    RecordedBuild.Paths
                );

        /// <summary>評価一件の取り込み</summary>
        private void AddEvaluation(int id, ProjectEvaluationFinishedEventArgs evaluated)
        {
            if (evaluated.ProjectFile is not { } file || !Path.IsPathFullyQualified(file))
            {
                return;
            }

            var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (
                var (name, value) in evaluated.Properties
                    as IEnumerable<KeyValuePair<string, string>>
                    ?? []
            )
            {
                if (PropertyNames.Contains(name))
                {
                    properties[name] = value;
                }
            }
            if (
                !evaluations.TryAdd(
                    id,
                    new Evaluation(
                        Path.GetFullPath(file),
                        properties,
                        References(file, evaluated.Items)
                    )
                )
            )
            {
                conflict ??= $"評価 {id} が '{evaluations[id].File}' と '{file}' に重複する";
            }
        }

        /// <summary>評価が ProjectReference に並べた project の絶対 path</summary>
        private static string[] References(string file, IEnumerable? items)
        {
            var directory = Path.GetDirectoryName(file)!;
            return
            [
                .. (items ?? Array.Empty<object>())
                    .OfType<DictionaryEntry>()
                    .Where(entry =>
                        entry.Key is string name
                        && string.Equals(
                            name,
                            "ProjectReference",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    .Select(entry => entry.Value)
                    .OfType<ITaskItem>()
                    .Select(item =>
                        Path.GetFullPath(
                            item.ItemSpec.Replace('\\', Path.DirectorySeparatorChar),
                            directory
                        )
                    ),
            ];
        }
    }

    /// <summary>project の評価一件の、対象の特定に使う値</summary>
    /// <param name="File">評価した project の絶対 path</param>
    /// <param name="Properties">対象の特定に使う property。名前の大小を区別しない</param>
    /// <param name="References">ProjectReference に並べた project の絶対 path</param>
    private sealed record Evaluation(
        string File,
        IReadOnlyDictionary<string, string> Properties,
        IReadOnlyList<string> References
    )
    {
        /// <summary>この評価の Csc task が compiler を起動するか。design-time の評価は引数だけを記録し、assembly を書かない</summary>
        public bool RunsCompiler => !IsTrue("DesignTimeBuild") && !IsTrue("SkipCompilerExecution");

        /// <summary>この評価が示す target framework の列。内側の評価は一つ、外側の評価は TargetFrameworks の全て</summary>
        public string[] DeclaredFrameworks =>
            (
                Value("TargetFramework")
                ?? Value("TargetFrameworks")
                ?? Value("TargetFrameworkVersion")
                ?? ""
            ).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        /// <summary>この評価の project がテストなら、そのテストを走らせる runner</summary>
        private NativeRunner? TestRunner
        {
            get
            {
                if (IsTrue("IsTestingPlatformApplication"))
                {
                    return NativeRunner.TestingPlatformApplication;
                }
                return IsTrue("IsTestProject") ? NativeRunner.Vstest : null;
            }
        }

        /// <summary>この評価の compile と、評価が示す出力の記録</summary>
        /// <param name="invocation">CoreCompile が起動した csc</param>
        /// <returns>target framework と配備先を添えた compile の記録</returns>
        public RecordedCompilation Compiled(CscInvocation invocation) =>
            new(
                invocation,
                Value("TargetFramework") ?? Value("TargetFrameworkVersion") ?? "",
                PathOf("TargetPath"),
                PathOf("TargetRefPath")
            )
            {
                TestRunner = TestRunner,
            };

        /// <summary>空でない property の値。無ければ不在</summary>
        private string? Value(string name) =>
            Properties.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value.Trim()
                : null;

        /// <summary>有効と評価された property か</summary>
        private bool IsTrue(string name) =>
            string.Equals(Value(name), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>path を表す property の、project directory を基準にした絶対 path。無ければ不在</summary>
        private string? PathOf(string name) =>
            Value(name) is { } value ? Path.GetFullPath(value, Path.GetDirectoryName(File)!) : null;
    }
}
