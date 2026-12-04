using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Mutation.Infrastructure.Dotnet;

[assembly: InternalsVisibleTo("Mutation.Tests")]

namespace Mutation.Infrastructure.Reference;

/// <summary>子 process 一つの終わり方と出力</summary>
/// <param name="ExitCode">終了コード。止めたか起動できなければ不在</param>
/// <param name="TimedOut">期限を超えて止めたか</param>
/// <param name="Cancelled">取り消しを受けて止めたか</param>
/// <param name="StartFailure">安全な起動か停止を確認できなかった理由</param>
/// <param name="OutputTail">標準出力と標準エラーの末尾</param>
/// <param name="ElapsedMs">所要時間</param>
internal sealed record ChildExit(
    int? ExitCode,
    bool TimedOut,
    bool Cancelled,
    string? StartFailure,
    string OutputTail,
    double ElapsedMs
);

/// <summary>基準経路の子 process の起動と終了時の隔離範囲の停止</summary>
internal static class ChildProcesses
{
    /// <summary>残す出力の末尾の文字数。出力がこの長さに達したら先頭は失われている</summary>
    internal const int TailLength = 8000;

    /// <summary>process の終了後に出力の吸い上げを待つ時間</summary>
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(10);

    /// <summary>dotnet の子 process を build server と常駐 node なしで動かす環境変数</summary>
    private static readonly KeyValuePair<string, string>[] IsolatedDotnet =
    [
        new("MSBUILDDISABLENODEREUSE", "1"),
        new("DOTNET_CLI_USE_MSBUILD_SERVER", "0"),
        new("UseSharedCompilation", "false"),
        new("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
        new("DOTNET_NOLOGO", "1"),
    ];

    /// <summary>dotnet host で引数を実行した終わり方の観測</summary>
    /// <param name="arguments">dotnet へ渡す引数</param>
    /// <param name="workingDirectory">作業 directory</param>
    /// <param name="timeout">期限</param>
    /// <param name="environmentEntry">子 process だけに渡す追加の環境変数</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>終わり方と出力</returns>
    public static Task<ChildExit> RunDotnetAsync(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellation,
        KeyValuePair<string, string>? environmentEntry = null
    ) => RunAsync(Command(arguments), workingDirectory, timeout, environmentEntry, cancellation);

    /// <summary>dotnet host と引数を並べた起動の記述</summary>
    /// <param name="arguments">dotnet へ渡す引数</param>
    /// <returns>実行 file と引数</returns>
    public static IReadOnlyList<string> Command(IReadOnlyList<string> arguments) => [DotnetHost.Resolve(), .. arguments];

    /// <summary>子 process の実行と終わり方の観測</summary>
    /// <param name="command">実行 file と引数</param>
    /// <param name="workingDirectory">子の作業 directory</param>
    /// <param name="timeout">子の実行期限</param>
    /// <param name="environmentEntry">子だけに渡す追加の環境変数</param>
    /// <param name="cancellation">走行の取り消し要求</param>
    /// <returns>終わり方と出力</returns>
    internal static async Task<ChildExit> RunAsync(
        IReadOnlyList<string> command,
        string workingDirectory,
        TimeSpan timeout,
        KeyValuePair<string, string>? environmentEntry,
        CancellationToken cancellation
    )
    {
        var watch = Stopwatch.StartNew();
        if (cancellation.IsCancellationRequested)
        {
            return new ChildExit(null, false, true, null, "", watch.Elapsed.TotalMilliseconds);
        }

        var linux = OperatingSystem.IsLinux();
        using var process = new Process();
        try
        {
            process.StartInfo = StartInfo(command, workingDirectory, environmentEntry, linux);
            process.Start();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            var reason = linux ? $"Linux process containment could not start via setsid: {error.Message}" : error.Message;
            return new ChildExit(null, false, false, reason, "", watch.Elapsed.TotalMilliseconds);
        }

        using var control = linux ? process.StandardInput : null;
        var output = new StringBuilder();
        var stderr = Drain(process.StandardError, output, linux);
        var drains = Task.WhenAll(Drain(process.StandardOutput, output, readExitCode: false), (Task)stderr);
        var (timedOut, cancelled, stopUnconfirmed) = await WaitAsync(process, control, timeout, cancellation).ConfigureAwait(false);
        // 隔離範囲の外へ移った子孫が出力を保持し得るため無期限の吸い上げは不可
        if (!stopUnconfirmed && !drains.IsCompleted)
        {
            await Task.WhenAny(drains, Task.Delay(DrainGrace, CancellationToken.None)).ConfigureAwait(false);
        }

        var observedCode = linux && stderr.IsCompletedSuccessfully ? await stderr.ConfigureAwait(false) : null;
        var (exitCode, failure) = (stopUnconfirmed, timedOut || cancelled) switch
        {
            (true, _) => ((int?)null, "Could not confirm Linux process-group cleanup."),
            (_, true) => (null, null),
            _ => ReadExit(process.ExitCode, observedCode, linux),
        };
        return new ChildExit(
            exitCode,
            timedOut,
            cancelled,
            failure,
            Tail(output),
            watch.Elapsed.TotalMilliseconds
        );
    }

    /// <summary>常駐を止めた基準経路の起動情報</summary>
    /// <param name="command">実行 file と引数</param>
    /// <param name="workingDirectory">子の作業 directory</param>
    /// <param name="environmentEntry">子だけに渡す追加の環境変数</param>
    /// <param name="linux">専用 process group を使う Linux 起動の場合に true</param>
    /// <returns>出力を吸い上げる直接起動の準備</returns>
    private static ProcessStartInfo StartInfo(
        IReadOnlyList<string> command,
        string workingDirectory,
        KeyValuePair<string, string>? environmentEntry,
        bool linux
    )
    {
        var startInfo = linux ? LinuxChildProcess.StartInfo() : new ProcessStartInfo(command[0]);
        startInfo.WorkingDirectory = workingDirectory;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.UseShellExecute = false;
        for (var i = linux ? 0 : 1; i < command.Count; i++)
        {
            startInfo.ArgumentList.Add(command[i]);
        }

        foreach (var (name, value) in IsolatedDotnet)
        {
            startInfo.Environment[name] = value;
        }

        if (environmentEntry is { } entry)
        {
            startInfo.Environment[entry.Key] = entry.Value;
        }

        // 基準経路は変異を source に当てるので、schemata の活性化の指示を子孫へ渡さない
        startInfo.Environment.Remove("MUTATION_ACTIVE");
        return startInfo;
    }

    /// <summary>終了か期限に達するまでの監視</summary>
    /// <param name="process">起動済みの監視 process か直接起動した root</param>
    /// <param name="control">Linux で停止を要求する制御 pipe の書き口</param>
    /// <param name="timeout">期限</param>
    /// <param name="cancellation">走行の取り消し要求</param>
    /// <returns>期限切れか取り消しか停止確認の失敗</returns>
    private static async Task<(bool TimedOut, bool Cancelled, bool StopUnconfirmed)> WaitAsync(
        Process process,
        StreamWriter? control,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return (false, false, false);
        }
        catch (OperationCanceledException)
        {
            if (control is null)
            {
                Kill(process);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            else if (!await LinuxChildProcess.StopAsync(process, control, DrainGrace).ConfigureAwait(false))
            {
                return (false, false, true);
            }

            var cancelled = cancellation.IsCancellationRequested;
            return (!cancelled, cancelled, false);
        }
    }

    /// <summary>監視が止まった後の root の終了コードの確定</summary>
    /// <param name="processExitCode">監視 process か直接起動した root の終了コード</param>
    /// <param name="observedCode">監視から受け取った root の終了コード</param>
    /// <param name="linux">専用 process group を使う Linux 起動の場合に true</param>
    /// <returns>root の終了コードか専用 group の確認失敗</returns>
    private static (int? ExitCode, string? Failure) ReadExit(int processExitCode, int? observedCode, bool linux)
    {
        if (!linux)
        {
            return (processExitCode, null);
        }

        if (processExitCode != LinuxChildProcess.KilledExitCode)
        {
            return (null, "Could not confirm Linux process-group cleanup (requires setsid, /bin/sh, and /proc/self/stat).");
        }

        return observedCode.HasValue
            ? (observedCode, null)
            : (null, "The Linux process supervisor did not report the root exit code.");
    }

    /// <summary>子孫ごとの停止。期限と同時に終わった process は殺す対象が無い</summary>
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // 既に終わっている
        }
    }

    /// <summary>子 process の出力の上限付きの吸い上げ</summary>
    /// <param name="reader">出力を受け取る口</param>
    /// <param name="sink">両方の出力を混ぜた末尾の記録</param>
    /// <param name="readExitCode">監視専用の出力として終了コードを読む場合に true</param>
    /// <returns>監視から受けた root の終了コード。制御行が無ければ不在</returns>
    private static async Task<int?> Drain(TextReader reader, StringBuilder sink, bool readExitCode)
    {
        int? exitCode = null;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (readExitCode && LinuxChildProcess.ReadExitCode(line) is { } code)
            {
                exitCode = code;
                continue;
            }

            lock (sink)
            {
                sink.AppendLine(line);
                if (sink.Length > TailLength * 2)
                {
                    sink.Remove(0, sink.Length - TailLength);
                }
            }
        }

        return exitCode;
    }

    /// <summary>出力の末尾</summary>
    private static string Tail(StringBuilder output)
    {
        string text;
        lock (output)
        {
            text = output.ToString();
        }

        return text.Length <= TailLength ? text : text[^TailLength..];
    }
}
