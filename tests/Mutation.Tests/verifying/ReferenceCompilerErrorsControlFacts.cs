using Mutation.Infrastructure.Reference;
using TUnit.Core;
using static Mutation.Tests.RecordedCscBuild;
using Error = Microsoft.Build.Logging.StructuredLogger.Error;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;
using Project = Microsoft.Build.Logging.StructuredLogger.Project;

namespace Mutation.Tests;

/// <summary>成功した対照の csc と引数を照らしてから source の行の診断を source の拒否に帰属させる条件の検査</summary>
public sealed class ReferenceCompilerErrorsControlFacts
{
    /// <summary>参照を落とした csc が source の行に出す診断は対照と引数が異なるので source の拒否にしない判定</summary>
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

    /// <summary>対照の csc 以外の task が同じ引数の列を記録していても対照の csc と一致したことにしない判定</summary>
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

    /// <summary>対照が成功していなければ source の行の診断でも source の拒否にしない判定</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_control_that_did_not_succeed_attributes_nothing()
    {
        var failed = Recorded(false, CommandLine, Located("S1172"));

        await Assert
            .That(ReferenceCompilerErrors.Unattributable(failed, Recorded(false, CommandLine)))
            .IsNotNull();
    }

    /// <summary>対照の無い元の build でも位置の条件を同じように適用する判定</summary>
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
}
