using Mutation.Infrastructure.Reference;
using TUnit.Core;
using static Mutation.Tests.RecordedCscBuild;
using Error = Microsoft.Build.Logging.StructuredLogger.Error;
using Folder = Microsoft.Build.Logging.StructuredLogger.Folder;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;
using Project = Microsoft.Build.Logging.StructuredLogger.Project;

namespace Mutation.Tests;

/// <summary>非零終了の build を project の compile 方針による source の拒否に帰属させる条件の検査</summary>
public sealed class ReferenceCompilerErrorsFacts
{
    /// <summary>方針で error にした analyzer の診断と通常の compiler の診断を code を問わず source の拒否とする判定</summary>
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

    /// <summary>位置の無い compiler の診断と task が補った位置の error は CS で始まっても source の拒否にしない判定</summary>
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

    /// <summary>source の行の診断に位置の無い診断が一つでも混ざれば source の拒否にしない判定</summary>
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

    /// <summary>compiler の外の task が error 要素の位置で出した error を source の拒否にしない判定</summary>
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

    /// <summary>どの task の下にも無い error は source の行を指していても source の拒否にしない判定</summary>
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

    /// <summary>MSBuild の error が無く StructuredLogger の失敗の要約だけがある build を source の拒否にしない判定</summary>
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
}
