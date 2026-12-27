using Microsoft.Build.Framework;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using BinaryLogger = Microsoft.Build.Logging.StructuredLogger.BinaryLogger;
using Build = Microsoft.Build.Logging.StructuredLogger.Build;
using BuildError = Microsoft.Build.Logging.StructuredLogger.BuildError;
using Error = Microsoft.Build.Logging.StructuredLogger.Error;
using EventArgsDispatcher = Microsoft.Build.Logging.StructuredLogger.EventArgsDispatcher;
using Folder = Microsoft.Build.Logging.StructuredLogger.Folder;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;
using Project = Microsoft.Build.Logging.StructuredLogger.Project;
using Target = Microsoft.Build.Logging.StructuredLogger.Target;

namespace Mutation.Tests;

/// <summary>非零終了の build を、project の compile 方針による source の拒否に帰属させる条件の検査</summary>
/// <remarks>MSBuild が binlog に残す形に合わせ、位置の無い compiler の診断は task 名 CSC の位置、task の位置の無い error は task 要素の位置で記録する</remarks>
public sealed class ReferenceCompilerErrorsFacts
{
    /// <summary>compile した project の file</summary>
    private static readonly string ProjectFile = Path.Combine(
        Path.GetTempPath(),
        "policy-fixture",
        "Target.csproj"
    );

    /// <summary>csc に渡した source の絶対 path</summary>
    private static readonly string Source = Path.Combine(
        Path.GetDirectoryName(ProjectFile)!,
        "Policy.cs"
    );

    /// <summary>Csc task 要素を持つ SDK の targets</summary>
    private const string CompilerTargets = "/sdk/Roslyn/Microsoft.CSharp.Core.targets";

    /// <summary>SDK と同じく project 相対の source を渡す csc の command line</summary>
    private const string CommandLine =
        "/sdk/Roslyn/bincore/csc /noconfig /warnaserror+ /out:obj/Release/net10.0/Target.dll "
        + "/reference:/packs/System.Runtime.dll /analyzer:/analyzers/Policy.dll Policy.cs";

    /// <summary>方針で error にした analyzer の診断と通常の compiler の診断は、code を問わず source の拒否である</summary>
    /// <param name="code">source の行を指す診断の code</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("S1172")]
    [Arguments("IDE0060")]
    [Arguments("CS0029")]
    public async Task Located_diagnostics_in_compiled_sources_are_source_rejection(string code)
    {
        var failed = Recorded(false, CommandLine, Located(code), Located(code, 73));

        await Assert
            .That(ReferenceCompilerErrors.Unattributable(failed, Recorded(true, CommandLine)))
            .IsNull();
    }

    /// <summary>位置の無い compiler の診断と task が補った位置の error は、CS で始まっても source の拒否にしない</summary>
    /// <param name="code">error の code</param>
    /// <param name="file">MSBuild が記録した位置の file</param>
    /// <param name="line">MSBuild が記録した位置の行</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("CS0006", "CSC", 0)]
    [Arguments("CS8785", "CSC", 0)]
    [Arguments("AD0001", "CSC", 0)]
    [Arguments("CS2001", "CSC", 0)]
    [Arguments("MSB6006", CompilerTargets, 277)]
    [Arguments("CS0016", "Target.csproj", 0)]
    [Arguments("CS0016", "Policy.cs", 0)]
    public async Task Diagnostics_without_a_compiled_source_line_are_infrastructure(
        string code,
        string file,
        int line
    )
    {
        var failed = Recorded(
            false,
            CommandLine,
            new Error
            {
                Code = code,
                File = file,
                LineNumber = line,
                Text = "external",
            }
        );

        await Assert
            .That(ReferenceCompilerErrors.Unattributable(failed, Recorded(true, CommandLine)))
            .Contains(code);
    }

    /// <summary>source の行の診断に位置の無い診断が一つでも混ざれば、source の拒否にしない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task One_unlocated_error_beside_located_policy_errors_is_infrastructure()
    {
        var failed = Recorded(
            false,
            CommandLine,
            Located("S1172"),
            new Error
            {
                Code = "CS0006",
                File = "CSC",
                Text = "Metadata file '/packs/Absent.dll' could not be found",
            }
        );

        await Assert
            .That(ReferenceCompilerErrors.Unattributable(failed, Recorded(true, CommandLine)))
            .Contains("CS0006");
    }

    /// <summary>参照を落とした csc が source の行に出す診断は、対照と引数が異なるので source の拒否にしない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Located_errors_from_compiler_inputs_unlike_the_control_are_infrastructure()
    {
        var withoutReference = CommandLine.Replace(
            " /reference:/packs/System.Runtime.dll",
            "",
            StringComparison.Ordinal
        );
        var failed = Recorded(false, withoutReference, Located("CS0246"));

        await Assert
            .That(ReferenceCompilerErrors.Unattributable(failed, Recorded(true, CommandLine)))
            .Contains(ProjectFile);
    }

    /// <summary>対照の csc 以外の task が同じ引数の列を記録していても、対照の csc と一致したことにしない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_compiler_tasks_of_the_control_confirm_the_arguments()
    {
        var withoutReference = CommandLine.Replace(
            " /reference:/packs/System.Runtime.dll",
            "",
            StringComparison.Ordinal
        );
        var control = Recorded(true, CommandLine);
        control
            .Children.OfType<Project>()
            .Single()
            .AddChild(new LoggedTask { Name = "Exec", CommandLineArguments = withoutReference });

        await Assert
            .That(
                ReferenceCompilerErrors.Unattributable(
                    Recorded(false, withoutReference, Located("CS0246")),
                    control
                )
            )
            .Contains(ProjectFile);
    }

    /// <summary>対照が成功していなければ、source の行の診断でも source の拒否にしない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_control_that_did_not_succeed_attributes_nothing()
    {
        var failed = Recorded(false, CommandLine, Located("S1172"));

        await Assert
            .That(ReferenceCompilerErrors.Unattributable(failed, Recorded(false, CommandLine)))
            .IsNotNull();
    }

    /// <summary>compiler の外の task が error 要素の位置で出した error は、source の拒否にしない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Errors_outside_the_compiler_are_infrastructure()
    {
        var failed = Recorded(false, CommandLine, Located("S1172"));
        var task = new LoggedTask { Name = "Error" };
        var errors = new Folder { Name = "Errors" };
        errors.AddChild(
            new Error
            {
                Code = "FIXTURE1",
                File = ProjectFile,
                LineNumber = 12,
                Text = "external",
            }
        );
        task.AddChild(errors);
        failed.Children.OfType<Project>().Single().AddChild(task);

        await Assert
            .That(ReferenceCompilerErrors.Unattributable(failed, Recorded(true, CommandLine)))
            .Contains("FIXTURE1");
    }

    /// <summary>どの task の下にも無い error は、source の行を指していても source の拒否にしない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Errors_outside_any_task_are_infrastructure()
    {
        var failed = Recorded(false, CommandLine);
        failed.Children.OfType<Project>().Single().AddChild(Located("NETSDK1045"));

        await Assert
            .That(ReferenceCompilerErrors.Unattributable(failed, Recorded(true, CommandLine)))
            .Contains("NETSDK1045");
    }

    /// <summary>MSBuild の error が無く、StructuredLogger の失敗の要約だけがある build は source の拒否にしない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_failed_build_without_recorded_errors_is_infrastructure() =>
        await Assert
            .That(
                ReferenceCompilerErrors.Unattributable(
                    Recorded(false, CommandLine),
                    Recorded(true, CommandLine)
                )
            )
            .IsNotNull();

    /// <summary>対照の無い元の build でも、位置の条件は同じに適用する</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Without_a_control_only_the_location_is_checked()
    {
        await Assert
            .That(
                ReferenceCompilerErrors.Unattributable(
                    Recorded(false, CommandLine, Located("CS0029")),
                    null
                )
            )
            .IsNull();
        await Assert
            .That(
                ReferenceCompilerErrors.Unattributable(
                    Recorded(false, CommandLine, new Error { Code = "CS0006", File = "CSC" }),
                    null
                )
            )
            .IsNotNull();
    }

    /// <summary>読めない binlog は source の拒否にしない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_missing_binlog_is_infrastructure()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.binlog");

        await Assert.That(ReferenceCompilerErrors.Unattributable(missing, null)).IsNotNull();
    }

    /// <summary>並べて判定する変異の build の binlog を同時に読んでも、別の binlog の project が混ざらないこと</summary>
    /// <remarks>読み取りの重なりは小さい binlog を多く読むほど起きるので、大きい binlog を少なく読む形にしない</remarks>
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

        static string ProjectOf(int log) => $"/{log}/p.csproj";

        static void Record(string binlog, string project)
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

    /// <summary>source の行を指す error</summary>
    /// <param name="code">診断の code</param>
    /// <param name="line">行</param>
    /// <returns>MSBuild が記録した形の error</returns>
    private static Error Located(string code, int line = 72) =>
        new()
        {
            Code = code,
            File = Source,
            LineNumber = line,
            ColumnNumber = 9,
            Text = "rejected by the project",
        };

    /// <summary>一つの project の CoreCompile で Csc が error を記録した build</summary>
    /// <param name="succeeded">build の成否</param>
    /// <param name="commandLine">Csc の command line</param>
    /// <param name="errors">Csc が記録した error</param>
    /// <returns>binlog を読んだ形の build。失敗なら StructuredLogger が足す失敗の要約も持つ</returns>
    private static Build Recorded(bool succeeded, string commandLine, params Error[] errors)
    {
        var build = new Build { Succeeded = succeeded };
        var project = new Project { Name = "Target.csproj", ProjectFile = ProjectFile };
        var target = new Target { Name = "CoreCompile" };
        var task = new LoggedTask { Name = "Csc", CommandLineArguments = commandLine };
        build.AddChild(project);
        project.AddChild(target);
        target.AddChild(task);
        if (errors.Length > 0)
        {
            var folder = new Folder { Name = "Errors" };
            foreach (var error in errors)
            {
                folder.AddChild(error);
            }

            task.AddChild(folder);
        }

        if (!succeeded)
        {
            build.AddChild(new BuildError { Text = "Build failed." });
        }

        return build;
    }
}
