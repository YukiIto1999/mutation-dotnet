using Microsoft.Build.Framework;
using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>成功した build の binlog からの compile と project の評価の読み取り</summary>
/// <remarks>
/// 数えるのは CoreCompile の中で起動した csc だけ
/// satellite assembly や Razor の宣言を作る csc も同じ task を使うが project の assembly の作成はなし
/// task は (node, project context, target) で target と project に対応付け
/// project は評価の id で評価に対応付け
/// 対応が一つに決まらない記録からの選択はなし
/// </remarks>
internal static partial class BinlogCompilations
{
    /// <summary>project の assembly を作る SDK の target の名前</summary>
    private const string CompileTarget = "CoreCompile";

    /// <summary>binlog に記録された全 project の compile と評価の読み取り</summary>
    /// <remarks>同じ project を target framework ごとに compile した記録は一つに畳まず評価が示す target framework と出力を添えて全て保存</remarks>
    /// <param name="binlogPath">読み取る binlog の path</param>
    /// <returns>
    /// 成功なら build の記録
    /// 読めないか成功した build の記録でなければその理由
    /// </returns>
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

    /// <summary>一回の build の event とその対応</summary>
    private sealed class BuildLog
    {
        /// <summary>評価の id ごとの評価</summary>
        private readonly Dictionary<int, Evaluation> evaluations = [];

        /// <summary>build した評価と project の組(node と project context ごと)</summary>
        private readonly Dictionary<
            (int Node, int Context),
            (int Evaluation, string? File)
        > projects = [];

        /// <summary>CoreCompile の実行</summary>
        private readonly HashSet<(int Node, int Context, int Target)> compileTargets = [];

        /// <summary>CoreCompile の中で起動した csc</summary>
        private readonly List<((int Node, int Context) Project, string CommandLine)> commands = [];

        /// <summary>build の終わりに記録された成否(終わりの記録が無ければ不在)</summary>
        private bool? succeeded;

        /// <summary>記録同士の食い違い</summary>
        private string? conflict;

        /// <summary>この記録を build の事実として使えない理由(使えれば不在)</summary>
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
        /// <returns>
        /// 成功なら build の記録
        /// csc の起動を評価に対応させられなければ失敗
        /// </returns>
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

            if (!evaluations.TryAdd(id, Evaluation.Of(file, evaluated)))
            {
                conflict ??= $"評価 {id} が '{evaluations[id].File}' と '{file}' に重複する";
            }
        }
    }
}
