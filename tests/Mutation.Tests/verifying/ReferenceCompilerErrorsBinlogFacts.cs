using Microsoft.Build.Framework;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using BinaryLogger = Microsoft.Build.Logging.StructuredLogger.BinaryLogger;
using EventArgsDispatcher = Microsoft.Build.Logging.StructuredLogger.EventArgsDispatcher;
using Project = Microsoft.Build.Logging.StructuredLogger.Project;

namespace Mutation.Tests;

/// <summary>変異の build の binlog を読めないときと並べて読むときの検査</summary>
public sealed class ReferenceCompilerErrorsBinlogFacts
{
    /// <summary>読めない binlog を source の拒否にしない判定</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_missing_binlog_is_infrastructure()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.binlog");

        await Assert.That(ReferenceCompilerErrors.Unattributable(missing, null)).IsNotNull();
    }

    /// <summary>並べて判定する変異の build の binlog を同時に読んでも別の binlog の project が混ざらないこと</summary>
    /// <remarks>読み取りの重なりは小さい binlog を多く読むほど起きるので大きい binlog を少なく読む形を取らない検査</remarks>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Binlogs_read_in_parallel_keep_their_own_projects()
    {
        const int logs = 8;
        const int reads = 1024;
        var root = Directory.CreateTempSubdirectory("parallel-binlogs");
        try
        {
            var binlogs = Enumerable
                .Range(0, logs)
                .Select(log => Path.Combine(root.FullName, $"{log}.binlog"))
                .ToArray();
            for (var log = 0; log < logs; log++)
            {
                Record(binlogs[log], ProjectOf(log));
            }

            var read = new string[reads];
            Parallel.For(
                0,
                reads,
                new ParallelOptions { MaxDegreeOfParallelism = 16 },
                at =>
                {
                    var names = new List<string>();
                    ReferenceCompilerErrors
                        .Read(binlogs[at % logs])!
                        .VisitAllChildren<Project>(project => names.Add(project.ProjectFile));
                    read[at] = string.Join(';', names);
                }
            );

            var mixed = Enumerable
                .Range(0, reads)
                .Where(at => read[at] != ProjectOf(at % logs))
                .Select(at => $"{ProjectOf(at % logs)} <- {read[at]}");
            await Assert.That(string.Join('\n', mixed)).IsEmpty();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>binlog に記録する project の file(番号ごとに別のもの)</summary>
    /// <param name="log">binlog の番号</param>
    /// <returns>番号を directory 名に持つ project の path</returns>
    private static string ProjectOf(int log) => $"/{log}/p.csproj";

    /// <summary>一つの project の開始と build の終了だけを記録した binlog の書き出し</summary>
    /// <param name="binlog">書き出す binlog の path</param>
    /// <param name="project">開始を記録する project の file</param>
    private static void Record(string binlog, string project)
    {
        var source = new EventArgsDispatcher();
        var logger = new BinaryLogger
        {
            Parameters = $"{binlog};ProjectImports=None;OmitInitialInfo",
        };
        logger.Initialize(source);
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
                BuildEventContext = new BuildEventContext(
                    0,
                    1,
                    1,
                    1,
                    1,
                    BuildEventContext.InvalidTargetId,
                    BuildEventContext.InvalidTaskId
                ),
            }
        );
        source.Dispatch(new BuildFinishedEventArgs("done", null, true));
        logger.Shutdown();
    }
}
