using System.Collections;
using Microsoft.Build.Framework;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TypeModeling.Domain;
using BinaryLogger = Microsoft.Build.Logging.StructuredLogger.BinaryLogger;
using EventArgsDispatcher = Microsoft.Build.Logging.StructuredLogger.EventArgsDispatcher;

namespace Mutation.Tests;

public sealed partial class BinlogCompilationsFacts
{
    /// <summary>一時 directory へ書く、手組みの build の記録</summary>
    private sealed class RecordedLog : IDisposable
    {
        private readonly EventArgsDispatcher source = new();
        private readonly BinaryLogger logger;
        private readonly string binlog;

        /// <summary>記録を始める binlog の作成</summary>
        public RecordedLog()
        {
            binlog = PathOf("build.binlog");
            logger = new BinaryLogger
            {
                Parameters = $"{binlog};ProjectImports=None;OmitInitialInfo",
            };
            logger.Initialize(source);
        }

        /// <summary>project と binlog を置く directory</summary>
        public string Root { get; } = Directory.CreateTempSubdirectory("binlog-facts").FullName;

        /// <summary>対象 project の path</summary>
        public string Sut => PathOf("Calc.csproj");

        /// <summary>テスト project の path</summary>
        public string Tests => PathOf("Checks.csproj");

        /// <summary>project directory の中の絶対 path</summary>
        public string PathOf(string name) => Path.Combine(Root, name);

        /// <summary>評価と build の開始の記録</summary>
        public void Project(
            int node,
            string project,
            string output,
            bool isTest = false,
            bool evaluated = true,
            string[]? references = null
        )
        {
            var context = Context(
                node,
                BuildEventContext.InvalidTargetId,
                BuildEventContext.InvalidTaskId
            );
            if (evaluated)
            {
                source.Dispatch(
                    new ProjectEvaluationFinishedEventArgs("finish")
                    {
                        ProjectFile = project,
                        BuildEventContext = context,
                        Properties = new Dictionary<string, string>
                        {
                            ["TargetFramework"] = "net10.0",
                            ["TargetPath"] = output,
                            ["IsTestProject"] = isTest.ToString(),
                        },
                        Items = (references ?? [])
                            .Select(include => new DictionaryEntry(
                                "ProjectReference",
                                new Item(include)
                            ))
                            .ToArray(),
                    }
                );
            }
            source.Dispatch(
                new ProjectStartedEventArgs(
                    "start",
                    "",
                    project,
                    "Build",
                    Array.Empty<object>(),
                    Array.Empty<object>()
                )
                {
                    BuildEventContext = context,
                }
            );
        }

        /// <summary>target の中で起動した csc の記録</summary>
        public void Compile(int node, string target, int targetId, string commandLine)
        {
            source.Dispatch(
                new TargetStartedEventArgs("start", null, target, Sut, Sut)
                {
                    BuildEventContext = Context(node, targetId, BuildEventContext.InvalidTaskId),
                }
            );
            source.Dispatch(
                new TaskCommandLineEventArgs(commandLine, "Csc", MessageImportance.High)
                {
                    BuildEventContext = Context(node, targetId, 1),
                }
            );
        }

        /// <summary>手組みの event 一件の記録</summary>
        public void Dispatch(BuildEventArgs args) => source.Dispatch(args);

        /// <summary>記録の終了と読み取り</summary>
        /// <param name="succeeded">build の終わりの成否。不在なら終わりを記録しない</param>
        public Result<RecordedBuild, PipelineFailure> Read(bool? succeeded)
        {
            if (succeeded is { } success)
            {
                source.Dispatch(new BuildFinishedEventArgs("done", null, success));
            }
            logger.Shutdown();
            return BinlogCompilations.Read(binlog);
        }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(Root, recursive: true);

        /// <summary>node ごとに異なる評価を、同じ project context 番号で build する文脈</summary>
        public static BuildEventContext Context(int node, int target, int task) =>
            new(0, node, node, 1, 1, target, task);
    }

    /// <summary>名前だけを持つ評価の item</summary>
    /// <param name="include">item の値</param>
    private sealed class Item(string include) : ITaskItem
    {
        /// <inheritdoc />
        public string ItemSpec { get; set; } = include;

        /// <inheritdoc />
        public ICollection MetadataNames => Array.Empty<string>();

        /// <inheritdoc />
        public int MetadataCount => 0;

        /// <inheritdoc />
        public string GetMetadata(string metadataName) => "";

        /// <inheritdoc />
        public void SetMetadata(string metadataName, string metadataValue) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public void RemoveMetadata(string metadataName) => throw new NotSupportedException();

        /// <inheritdoc />
        public void CopyMetadataTo(ITaskItem destinationItem) => throw new NotSupportedException();

        /// <inheritdoc />
        public IDictionary CloneCustomMetadata() => new Dictionary<string, string>();
    }
}
