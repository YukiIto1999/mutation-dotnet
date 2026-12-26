using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Tests;

/// <summary>binlog の task の記録からの、csc 呼び出しの復元の検査</summary>
public sealed class CscCommandLineFacts
{
    /// <summary>task を記録した project</summary>
    private const string ProjectFile = "/work/Subject/Subject.csproj";

    /// <summary>Csc task の、出力を持つ実装 assembly の command line だけを csc 呼び出しに復元し、出力を project の directory から解決すること</summary>
    /// <param name="name">task の名前</param>
    /// <param name="commandLine">task が記録した command line</param>
    /// <param name="output">復元した呼び出しの出力の path。復元しなければ空</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("Csc", "/usr/bin/csc /target:library /out:obj/Subject.dll Subject.cs", "/work/Subject/obj/Subject.dll")]
    [Arguments("Vbc", "/usr/bin/vbc /target:library /out:obj/Subject.dll Subject.vb", "")]
    [Arguments("Csc", "/usr/bin/csc /target:library /refonly /out:obj/ref/Subject.dll Subject.cs", "")]
    [Arguments("Csc", "", "")]
    public async System.Threading.Tasks.Task Only_a_csc_task_with_an_implementation_output_is_restored(string name, string commandLine, string output)
    {
        var project = new Project { Name = "Subject.csproj", ProjectFile = ProjectFile };
        var task = new LoggedTask { Name = name, CommandLineArguments = commandLine };
        project.AddChild(task);

        var restored = CscCommandLine.Parse(task);

        await Assert.That(restored?.Invocation.OutputPath ?? "").IsEqualTo(output);
    }
}
