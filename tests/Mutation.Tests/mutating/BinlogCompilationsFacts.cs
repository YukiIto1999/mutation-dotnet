using System.Collections;
using Microsoft.Build.Framework;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using TypeModeling.Domain;
using BinaryLogger = Microsoft.Build.Logging.StructuredLogger.BinaryLogger;
using EventArgsDispatcher = Microsoft.Build.Logging.StructuredLogger.EventArgsDispatcher;

namespace Mutation.Tests;

/// <summary>binlog の event からの、compile と評価の対応の検査</summary>
[NotInParallel]
public sealed partial class BinlogCompilationsFacts
{
    /// <summary>対象 project の node</summary>
    private const int SutNode = 1;

    /// <summary>テスト project の node。対象と同じ project context 番号を持つ</summary>
    private const int TestNode = 2;

    /// <summary>project の assembly を作る target の番号</summary>
    private const int CoreCompile = 1;

    /// <summary>同じ project context 番号を持つ別 node の対象とテストの compile を取り違えないこと</summary>
    [Test]
    public async Task Compiles_of_two_nodes_with_the_same_context_number_belong_to_their_own_projects()
    {
        using var log = new RecordedLog();
        log.Project(SutNode, log.Sut, "Calc.dll");
        log.Project(
            TestNode,
            log.Tests,
            "Checks.dll",
            isTest: true,
            references: ["../Calc.csproj"]
        );
        log.Compile(
            TestNode,
            "CoreCompile",
            CoreCompile,
            "csc /out:Checks.dll /reference:Calc.dll"
        );
        log.Compile(SutNode, "CoreCompile", CoreCompile, "csc /out:Calc.dll");

        var read = log.Read(succeeded: true);

        await Assert.That(read.IsFailed(out _, out var build)).IsFalse();
        await Assert
            .That(
                build!
                    .Compilations.Select(c =>
                        (
                            c.Invocation.ProjectFile,
                            c.Invocation.OutputPath,
                            c.TargetFramework,
                            c.TestRunner
                        )
                    )
                    .ToArray()
            )
            .IsEquivalentTo(
                new (string, string, string, NativeRunner?)[]
                {
                    (log.Tests, log.PathOf("Checks.dll"), "net10.0", NativeRunner.Vstest),
                    (log.Sut, log.PathOf("Calc.dll"), "net10.0", null),
                }
            );
        await Assert
            .That(build.References[log.Tests].ToArray())
            .IsEquivalentTo([Path.GetFullPath("../Calc.csproj", log.Root)]);
        await Assert.That(build.Frameworks[log.Sut].ToArray()).IsEquivalentTo(["net10.0"]);
    }

    /// <summary>終わりの記録が無いか失敗した build を、成功した build の記録として使わないこと</summary>
    /// <param name="succeeded">build の終わりの成否。不在なら終わりを記録しない</param>
    /// <param name="reason">使えない理由</param>
    [Test]
    [Arguments(null, "build の終わりの記録がない")]
    [Arguments(false, "失敗した build の記録である")]
    public async Task A_build_that_did_not_finish_successfully_is_not_a_record(
        bool? succeeded,
        string reason
    )
    {
        using var log = new RecordedLog();
        log.Project(SutNode, log.Sut, "Calc.dll");
        log.Compile(SutNode, "CoreCompile", CoreCompile, "csc /out:Calc.dll");

        var read = log.Read(succeeded);

        await Assert
            .That(read.IsFailed(out var failed, out _) ? failed.Failure : null)
            .IsEqualTo(
                new PipelineFailure.BuildRecordUnreadable(log.PathOf("build.binlog"), reason)
            );
    }

    /// <summary>地域化した resource の satellite assembly を作る csc を、project の compile に数えないこと</summary>
    [Test]
    public async Task A_satellite_assembly_compile_is_not_a_compile_of_the_project()
    {
        using var log = new RecordedLog();
        log.Project(SutNode, log.Sut, "Calc.dll");
        log.Compile(SutNode, "CoreCompile", CoreCompile, "csc /out:Calc.dll");
        log.Compile(SutNode, "GenerateSatelliteAssemblies", 2, "csc /out:ja/Calc.resources.dll");

        var read = log.Read(succeeded: true);

        await Assert.That(read.IsFailed(out _, out var build)).IsFalse();
        await Assert
            .That(build!.Compilations.Select(c => c.Invocation.OutputPath).ToArray())
            .IsEquivalentTo([log.PathOf("Calc.dll")]);
    }

    /// <summary>参照専用の assembly だけを作る csc と、出力の指定の無い csc を、compile に数えないこと</summary>
    /// <param name="commandLine">Csc task が記録した command line</param>
    [Test]
    [Arguments("csc /refonly /out:Calc.dll")]
    [Arguments("csc /target:library Calc.cs")]
    public async Task A_compile_without_an_implementation_assembly_is_not_counted(
        string commandLine
    )
    {
        using var log = new RecordedLog();
        log.Project(SutNode, log.Sut, "Calc.dll");
        log.Compile(SutNode, "CoreCompile", CoreCompile, commandLine);

        var read = log.Read(succeeded: true);

        await Assert.That(read.IsFailed(out _, out var build)).IsFalse();
        await Assert.That(build!.Compilations).IsEmpty();
    }

    /// <summary>引数だけを記録して compiler を起動しない評価の csc を、compile に数えないこと</summary>
    /// <param name="property">compiler を起動させない property の名前</param>
    [Test]
    [Arguments("SkipCompilerExecution")]
    [Arguments("DesignTimeBuild")]
    public async Task A_compile_that_skips_the_compiler_is_not_counted(string property)
    {
        using var log = new RecordedLog();
        log.Dispatch(Evaluated(log.Sut, property, "true"));
        log.Dispatch(Started(log.Sut));
        log.Compile(SutNode, "CoreCompile", CoreCompile, "csc /out:Calc.dll");

        var read = log.Read(succeeded: true);

        await Assert.That(read.IsFailed(out _, out var build)).IsFalse();
        await Assert.That(build!.Compilations).IsEmpty();
    }

    /// <summary>評価の記録の無い project の csc を、推測で補わずに失敗にすること</summary>
    [Test]
    public async Task A_compile_without_its_evaluation_is_unresolved()
    {
        using var log = new RecordedLog();
        log.Project(SutNode, log.Sut, "Calc.dll", evaluated: false);
        log.Compile(SutNode, "CoreCompile", CoreCompile, "csc /out:Calc.dll");

        var read = log.Read(succeeded: true);

        await Assert
            .That(
                read.IsFailed(out var failed, out _)
                    && failed.Failure
                        is PipelineFailure.CompilationUnresolved { ProjectPath: var path }
                    && path == log.Sut
            )
            .IsTrue();
    }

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
