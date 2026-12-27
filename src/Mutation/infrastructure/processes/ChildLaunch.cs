using System.Diagnostics;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Processes;

/// <summary>build server と常駐 node を残さず、出力を吸い上げられる子 process の起動の準備</summary>
internal static class ChildLaunch
{
    /// <summary>dotnet の子 process を build server と常駐 node なしで動かす環境変数</summary>
    private static readonly KeyValuePair<string, string>[] IsolatedDotnet =
    [
        new("MSBUILDDISABLENODEREUSE", "1"),
        new("DOTNET_CLI_USE_MSBUILD_SERVER", "0"),
        new("UseSharedCompilation", "false"),
        new("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
        new("DOTNET_NOLOGO", "1"),
    ];

    /// <summary>常駐を止めた起動情報</summary>
    /// <param name="command">実行 file と引数</param>
    /// <param name="workingDirectory">子の作業 directory</param>
    /// <param name="environmentEntry">子だけに渡す追加の環境変数</param>
    /// <param name="exitFile">専用 process group を使う Linux 起動で、監視が root の終了コードを書く file。それ以外は不在</param>
    /// <returns>出力を吸い上げる直接起動の準備</returns>
    public static ProcessStartInfo StartInfo(
        IReadOnlyList<string> command,
        string workingDirectory,
        KeyValuePair<string, string>? environmentEntry,
        string? exitFile
    )
    {
        var startInfo = exitFile is not null
            ? LinuxChildProcess.StartInfo(exitFile)
            : new ProcessStartInfo(command[0]);
        startInfo.WorkingDirectory = workingDirectory;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        for (var i = exitFile is not null ? 0 : 1; i < command.Count; i++)
        {
            startInfo.ArgumentList.Add(command[i]);
        }

        foreach (var (name, value) in IsolatedDotnet)
        {
            startInfo.Environment[name] = value;
        }

        ChildEnvironment.Prepare(startInfo);

        if (environmentEntry is { } entry)
        {
            startInfo.Environment[entry.Key] = entry.Value;
        }

        return startInfo;
    }
}
