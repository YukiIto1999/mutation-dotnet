using Microsoft.Build.Framework;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using BinaryLogger = Microsoft.Build.Logging.StructuredLogger.BinaryLogger;
using EventArgsDispatcher = Microsoft.Build.Logging.StructuredLogger.EventArgsDispatcher;

namespace Mutation.Tests;

/// <summary>並列ビルドにおける実コンパイルの帰属の検査</summary>
[NotInParallel]
public sealed class BinlogSelectionFacts
{
    /// <summary>同じプロジェクト文脈番号を持つ別ノードのテストと対象を取り違えないこと</summary>
    /// <param name="complete">ビルド成功の記録の有無</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Selection_requires_the_completed_build_and_the_compilers_of_both_nodes(bool complete)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "build.binlog");
            var source = new EventArgsDispatcher();
            var logger = new BinaryLogger { Parameters = $"{path};ProjectImports=None;OmitInitialInfo" };
            logger.Initialize(source);
            var sut = Path.Combine(dir.FullName, "Calc.csproj");
            var tests = Path.Combine(dir.FullName, "Checks.csproj");
            BuildEventContext Context(int node) => new(0, node, node, 1, 1, 1, 1);
            void Begin(int node, string project, string output, bool test)
            {
                var context = Context(node);
                source.Dispatch(new ProjectEvaluationStartedEventArgs("start") { ProjectFile = project, BuildEventContext = context });
                source.Dispatch(new ProjectEvaluationFinishedEventArgs("finish")
                {
                    ProjectFile = project, BuildEventContext = context,
                    Properties = new Dictionary<string, string> { ["TargetFramework"] = "net10.0", ["TargetPath"] = output, ["IsTestProject"] = test.ToString() },
                });
                source.Dispatch(new ProjectStartedEventArgs("start", "", project, "Build", Array.Empty<object>(), Array.Empty<object>()) { BuildEventContext = context });
                source.Dispatch(new TaskStartedEventArgs("start", null, project, project, "Csc") { BuildEventContext = context });
            }
            try
            {
                Begin(1, sut, "Calc.dll", false);
                Begin(2, tests, "Checks.dll", true);
                source.Dispatch(new TaskCommandLineEventArgs($"csc /out:Checks.dll /reference:\"{Path.Combine(dir.FullName, "Calc.dll")}\"", "Csc", MessageImportance.High) { BuildEventContext = Context(2) });
                source.Dispatch(new TaskCommandLineEventArgs("csc /out:Calc.dll", "Csc", MessageImportance.High) { BuildEventContext = Context(1) });
                if (complete) source.Dispatch(new BuildFinishedEventArgs("done", null, true));
            }
            finally
            {
                logger.Shutdown();
            }
            var result = BinlogCompilations.Select(path, new TargetProjects(sut, tests, "Release"));
            if (!complete)
            {
                await Assert.That(result.IsFailed(out var error, out _) && error.Failure is PipelineFailure.CompilationUnresolved).IsTrue();
                return;
            }
            await Assert.That(result.IsFailed(out _, out var pair)).IsFalse();
            await Assert.That(pair!.Sut.Invocation.OutputPath).IsEqualTo(Path.Combine(dir.FullName, "Calc.dll"));
            await Assert.That(pair.TestAssembly).IsEqualTo(Path.Combine(dir.FullName, "Checks.dll"));
            await Assert.That(pair.Test.TestRunner).IsEqualTo(NativeRunner.Vstest);
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
