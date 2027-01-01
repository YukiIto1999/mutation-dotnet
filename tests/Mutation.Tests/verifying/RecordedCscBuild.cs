using Build = Microsoft.Build.Logging.StructuredLogger.Build;
using BuildError = Microsoft.Build.Logging.StructuredLogger.BuildError;
using Error = Microsoft.Build.Logging.StructuredLogger.Error;
using Folder = Microsoft.Build.Logging.StructuredLogger.Folder;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;
using Project = Microsoft.Build.Logging.StructuredLogger.Project;
using Target = Microsoft.Build.Logging.StructuredLogger.Target;

namespace Mutation.Tests;

/// <summary>一つの project の CoreCompile で Csc が error を記録した build を binlog を読んだ形で組む足場</summary>
/// <remarks>
/// MSBuild が binlog に残す形に合わせた記録位置
/// 位置の無い compiler の診断は task 名 CSC の位置
/// task の位置の無い error は task 要素の位置
/// </remarks>
internal static class RecordedCscBuild
{
    /// <summary>compile した project の file</summary>
    internal static readonly string ProjectFile = Path.Combine(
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
    internal const string CompilerTargets = "/sdk/Roslyn/Microsoft.CSharp.Core.targets";

    /// <summary>SDK と同じく project 相対の source を渡す csc の command line</summary>
    internal const string CommandLine =
        "/sdk/Roslyn/bincore/csc /noconfig /warnaserror+ /out:obj/Release/net10.0/Target.dll "
        + "/reference:/packs/System.Runtime.dll /analyzer:/analyzers/Policy.dll Policy.cs";

    /// <summary>source の行を指す error</summary>
    /// <param name="code">診断の code</param>
    /// <param name="line">行</param>
    /// <returns>MSBuild が記録した形の error</returns>
    internal static Error Located(string code, int line = 72) =>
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
    /// <returns>
    /// binlog を読んだ形の build
    /// 失敗なら StructuredLogger が足す失敗の要約も持つ戻り値
    /// </returns>
    internal static Build Recorded(bool succeeded, string commandLine, params Error[] errors)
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
