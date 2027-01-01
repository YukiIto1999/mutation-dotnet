using Microsoft.Build.Logging.StructuredLogger;
using Microsoft.CodeAnalysis;
using Mutation.Domain;
using StructuredTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>binlog の Csc task に記録された command line からの csc 呼び出しの復元</summary>
internal static class CscCommandLine
{
    /// <summary>実装 assembly を出力する csc 呼び出しの復元</summary>
    /// <param name="projectFile">csc を起動した project の path</param>
    /// <param name="commandLine">Csc task が記録した command line</param>
    /// <returns>
    /// 呼び出しと実行 file の path(引数の前に記録されたもの)
    /// 参照専用か出力を特定できなければ不在
    /// </returns>
    public static (CscInvocation Invocation, string? Compiler)? Parse(
        string projectFile,
        string commandLine
    )
    {
        var arguments = CommandLineParser
            .SplitCommandLineIntoArguments(commandLine, removeHashComments: false)
            .ToList();
        var firstOption = arguments.FindIndex(IsOptionLike);
        var compiler = firstOption > 0 ? arguments[firstOption - 1] : null;
        if (firstOption > 0)
        {
            arguments.RemoveRange(0, firstOption);
        }
        // Csc task はこの二つの switch を必ずこの形で記述
        return
            !arguments.Contains("/refonly")
            && arguments.Find(argument => argument.StartsWith("/out:", StringComparison.Ordinal))
                is { } output
            ? (
                new CscInvocation(
                    Path.GetFullPath(projectFile),
                    arguments,
                    OutputPath(output, projectFile)
                ),
                compiler
            )
            : null;
    }

    /// <summary>binlog の木の task 一件の csc 呼び出しの復元</summary>
    /// <param name="task">binlog に記録された task</param>
    /// <returns>
    /// 呼び出しと実行 file の path(引数の前に記録されたもの)
    /// csc でないか参照専用か出力を特定できなければ不在
    /// </returns>
    public static (CscInvocation Invocation, string? Compiler)? Parse(StructuredTask task) =>
        task.Name == "Csc"
        && !string.IsNullOrEmpty(task.CommandLineArguments)
        && task.GetNearestParent<Project>() is { } project
            ? Parse(project.ProjectFile, task.CommandLineArguments)
            : null;

    /// <summary>
    /// token が csc のオプションに見えるかの判定
    /// Linux の絶対 path を誤認しない形
    /// </summary>
    private static bool IsOptionLike(string token) =>
        token.StartsWith('-')
        || token.StartsWith('@')
        || (token.StartsWith('/') && !token.AsSpan(1).Contains('/'));

    /// <summary>/out: 引数が指す絶対 path(project の directory が起点)</summary>
    private static string OutputPath(string argument, string projectFile) =>
        Path.GetFullPath(argument["/out:".Length..].Trim('"'), Path.GetDirectoryName(projectFile)!);
}
