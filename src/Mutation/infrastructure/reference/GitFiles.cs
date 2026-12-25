using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Git;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>基準経路の作業木における入力候補と無視された path の特定</summary>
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

    /// <summary>複写候補の file と無視 path の列挙</summary>
    /// <remarks>
    /// 複写候補には作業木で削除済みの追跡 file も含まれる。
    /// 道具の出力先の追跡していない file は走行中に道具が書き換えるので、複写候補に入れない
    /// </remarks>
    /// <param name="root">git の作業木の中の directory</param>
    /// <param name="output">道具の出力先の絶対 path。入力と区別できなければ不在</param>
    /// <returns>root 相対の複写候補と無視 path の組か git の失敗</returns>
    public static Result<(string[] Files, string[] Ignored), ReferenceFailure> List(string root, string? output)
    {
        var trackedRun = Run(root, ["ls-files", "-z", "--cached"]);
        if (trackedRun.IsFailed(out var failed, out var tracked))
        {
            return failed;
        }

        var untrackedRun = Run(root, ["ls-files", "-z", "--others", "--exclude-standard"]);
        if (untrackedRun.IsFailed(out failed, out var untracked))
        {
            return failed;
        }

        // 照合できない directory の中身を列挙しないため無視対象は directory 単位
        var ignoredRun = Run(root, ["ls-files", "-z", "--others", "--ignored", "--exclude-standard", "--directory"]);
        if (ignoredRun.IsFailed(out failed, out var ignored))
        {
            return failed;
        }

        string[] files = [.. Paths(tracked).Concat(Paths(untracked).Where(IsInput)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return Result.Succeeded((files, Paths(ignored)));

        bool IsInput(string path) => output is null || !WorkspacePaths.Contains(output, Path.GetFullPath(path, root));
    }

    /// <summary>Git の出力から得た相対 path の順序付き列</summary>
    /// <param name="output">NUL で区切られた path の出力</param>
    /// <returns>実行環境の区切りを使う path の列</returns>
    private static string[] Paths(string output) =>
        output
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.Replace('/', Path.DirectorySeparatorChar))
            .Order(StringComparer.Ordinal)
            .ToArray();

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
