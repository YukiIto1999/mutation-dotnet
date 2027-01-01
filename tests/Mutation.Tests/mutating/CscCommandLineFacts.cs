using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Tests;

/// <summary>binlog の task の記録から csc 呼び出しを復元する処理の検査</summary>
public sealed class CscCommandLineFacts
{
    /// <summary>task を記録した project</summary>
    private const string ProjectFile = "/work/Subject/Subject.csproj";

    /// <summary>Csc task の command line のうち出力を持つ実装 assembly のものだけを csc 呼び出しに復元して出力を project の directory から解決すること</summary>
    /// <param name="name">task の名前</param>
    /// <param name="commandLine">task が記録した command line</param>
    /// <param name="output">復元した呼び出しの出力の path(復元しなければ空)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(
        "Csc",
        "/usr/bin/csc /target:library /out:obj/Subject.dll Subject.cs",
        "/work/Subject/obj/Subject.dll"
    )]
    [Arguments("Vbc", "/usr/bin/vbc /target:library /out:obj/Subject.dll Subject.vb", "")]
    [Arguments(
        "Csc",
        "/usr/bin/csc /target:library /refonly /out:obj/ref/Subject.dll Subject.cs",
        ""
    )]
    [Arguments("Csc", "", "")]
    public async System.Threading.Tasks.Task Only_a_csc_task_with_an_implementation_output_is_restored(
        string name,
        string commandLine,
        string output
    )
    {
        var project = new Project { Name = "Subject.csproj", ProjectFile = ProjectFile };
        var task = new LoggedTask { Name = name, CommandLineArguments = commandLine };
        project.AddChild(task);

        var restored = CscCommandLine.Parse(task);

        await Assert.That(restored?.Invocation.OutputPath ?? "").IsEqualTo(output);
    }

    /// <summary>
    /// 引数の前に記録された実行 file を引数から分けてその後の引数を最初の一つから残すこと
    /// Linux の絶対 path を引数と取り違えないこと
    /// </summary>
    /// <param name="commandLine">task が記録した command line</param>
    /// <param name="compiler">引数の前に記録された実行 file の path(無ければ不在)</param>
    /// <param name="first">最初の引数</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("/usr/bin/csc /noconfig /out:Subject.dll", "/usr/bin/csc", "/noconfig")]
    [Arguments(
        "/usr/bin/dotnet exec /sdk/csc.dll -noconfig /out:Subject.dll",
        "/sdk/csc.dll",
        "-noconfig"
    )]
    [Arguments("/usr/bin/csc @shared.rsp /out:Subject.dll", "/usr/bin/csc", "@shared.rsp")]
    [Arguments("/noconfig /out:Subject.dll", null, "/noconfig")]
    public async System.Threading.Tasks.Task The_program_before_the_first_option_is_not_an_argument(
        string commandLine,
        string? compiler,
        string first
    )
    {
        var restored = CscCommandLine.Parse(ProjectFile, commandLine);

        await Assert.That(restored?.Compiler).IsEqualTo(compiler);
        await Assert
            .That(restored?.Invocation.Arguments.ToArray())
            .IsEquivalentTo([first, "/out:Subject.dll"]);
    }

    /// <summary>名前が # で始まる source とその後の引数を注釈として捨てないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async System.Threading.Tasks.Task A_source_named_with_a_hash_is_not_a_comment()
    {
        var restored = CscCommandLine.Parse(
            ProjectFile,
            "/usr/bin/csc /noconfig /out:Subject.dll #odd.cs Subject.cs"
        );

        await Assert
            .That(restored?.Invocation.Arguments.ToArray())
            .IsEquivalentTo(["/noconfig", "/out:Subject.dll", "#odd.cs", "Subject.cs"]);
    }
}
