using System.Diagnostics;
using System.Text;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Git;

/// <summary>git の一 command の実行と標準出力の取得</summary>
internal static class GitCommand
{
    /// <summary>directory を含む git の作業木の root</summary>
    /// <param name="directory">起点の directory</param>
    /// <returns>作業木の root の絶対 path か作業木の外にあるときなどの git の失敗の理由</returns>
    public static Result<string, string> TopLevel(string directory) =>
        Run(directory, "rev-parse", "--show-toplevel").IsFailed(out var failed, out var output)
            ? failed
            // git が path の後に足す改行は一つだけ
            // path 自身の空白は保持
            : Result.Succeeded(Path.GetFullPath(output.TrimEnd('\r', '\n')));

    /// <summary>作業 directory を含む repository での git の実行</summary>
    /// <param name="workingDirectory">git を起動する directory</param>
    /// <param name="arguments">git へ渡す引数</param>
    /// <returns>
    /// 標準出力の全体
    /// git を起動できないか失敗で終われば理由
    /// </returns>
    public static Result<string, string> Run(
        string workingDirectory,
        params IReadOnlyList<string> arguments
    )
    {
        if (GitLocator.Executable is not { } git)
        {
            return Result.Failed("PATH から git を見つけられない");
        }

        using var process = new Process { StartInfo = GitLocator.StartInfo(git, workingDirectory) };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        var errors = new StringBuilder();
        process.ErrorDataReceived += (_, line) => errors.AppendLine(line.Data);
        process.Start();
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0
            ? Result.Succeeded(output)
            : Result.Failed(
                $"git {string.Join(' ', arguments)} が {workingDirectory} で失敗した: {errors.ToString().Trim()}"
            );
    }
}
