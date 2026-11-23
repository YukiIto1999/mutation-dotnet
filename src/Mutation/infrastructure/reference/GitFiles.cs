using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Git;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>基準経路が複写する source の、git の作業木からの特定</summary>
/// <remarks>
/// 追跡中の file と、無視されていない未追跡の file を、作業木の現在の内容で写す。
/// 無視された file(build の成果物を含む)と `.git` は写さない
/// </remarks>
internal static class GitFiles
{
    /// <summary>directory を含む git の作業木の root</summary>
    /// <param name="directory">起点の directory</param>
    /// <returns>作業木の root の絶対 path か、作業木の外の失敗</returns>
    public static Result<string, ReferenceFailure> TopLevel(string directory)
    {
        var run = Run(directory, ["rev-parse", "--show-toplevel"]);
        if (run.IsFailed(out var failed, out var output))
        {
            return failed;
        }

        var top = output.Trim();
        return top.Length > 0
            ? Result.Succeeded(Path.GetFullPath(top))
            : Result.Failed(new ReferenceFailure("roots", $"{directory} を含む git の作業木を特定できない"));
    }

    /// <summary>root の下の、追跡中の file と無視されていない未追跡の file の相対 path</summary>
    /// <remarks>作業木から消した追跡中の file も列に残るので、存在の確認は複写側が行う</remarks>
    /// <param name="root">git の作業木の中の directory</param>
    /// <returns>root からの相対 path の列か、git の失敗</returns>
    public static Result<IReadOnlyList<string>, ReferenceFailure> List(string root)
    {
        // 作業木の root でない directory で実行した ls-files は、その directory の下だけを相対 path で返す
        var run = Run(root, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"]);
        if (run.IsFailed(out var failed, out var output))
        {
            return failed;
        }

        IReadOnlyList<string> files = output
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.Replace('/', Path.DirectorySeparatorChar))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return Result.Succeeded(files);
    }

    /// <summary>git の一 command の実行と標準出力の取得</summary>
    private static Result<string, ReferenceFailure> Run(string workingDirectory, IReadOnlyList<string> arguments)
    {
        ProcessStartInfo startInfo;
        try
        {
            startInfo = GitLocator.StartInfo(workingDirectory);
        }
        catch (InvalidOperationException error)
        {
            return Result.Failed(new ReferenceFailure("roots", error.Message));
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var stderr = new System.Text.StringBuilder();
        process.ErrorDataReceived += (_, e) => stderr.AppendLine(e.Data);
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0
            ? Result.Succeeded(output)
            : Result.Failed(
                new ReferenceFailure("roots", $"git {string.Join(' ', arguments)} が {workingDirectory} で失敗した: {stderr.ToString().Trim()}")
            );
    }
}
