using System.Diagnostics;
using System.Text;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Reference;

/// <summary>子 process 一つの終わり方と出力</summary>
/// <param name="ExitCode">終了コード。止めたか起動できなければ不在</param>
/// <param name="TimedOut">期限を超えて止めたか</param>
/// <param name="Cancelled">取り消しを受けて止めたか</param>
/// <param name="StartFailure">起動できなかった理由。起動できれば不在</param>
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

/// <summary>基準経路の子 process の起動、期限と取り消しでの子孫ごとの停止</summary>
internal static class ChildProcesses
{
    /// <summary>残す出力の末尾の文字数</summary>
    private const int TailLength = 8000;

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
    private static async Task<ChildExit> RunAsync(
        IReadOnlyList<string> command,
        string workingDirectory,
        TimeSpan timeout,
        KeyValuePair<string, string>? environmentEntry,
        CancellationToken cancellation
    )
    {
        var watch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = StartInfo(command, workingDirectory, environmentEntry) };
        try
        {
            process.Start();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new ChildExit(null, false, false, error.Message, "", watch.Elapsed.TotalMilliseconds);
        }

        var output = new StringBuilder();
        var drains = Task.WhenAll(Drain(process.StandardOutput, output), Drain(process.StandardError, output));
        var (timedOut, cancelled) = await WaitAsync(process, timeout, cancellation).ConfigureAwait(false);
        // 出力を受け継いだ孫 process が残っても待ち続けない
        await Task.WhenAny(drains, Task.Delay(DrainGrace, CancellationToken.None)).ConfigureAwait(false);
        return new ChildExit(
            timedOut || cancelled ? null : process.ExitCode,
            timedOut,
            cancelled,
            null,
            Tail(output),
            watch.Elapsed.TotalMilliseconds
        );
    }

    /// <summary>出力を読み、dotnet の常駐を止め、schemata の活性化の指示を外した起動情報</summary>
    private static ProcessStartInfo StartInfo(
        IReadOnlyList<string> command,
        string workingDirectory,
        KeyValuePair<string, string>? environmentEntry
    )
    {
        var startInfo = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in command.Skip(1))
        {
            startInfo.ArgumentList.Add(argument);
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

    /// <summary>終了か期限か取り消しまでの待機。止めるときは子孫ごと殺す</summary>
    private static async Task<(bool TimedOut, bool Cancelled)> WaitAsync(
        Process process,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return (false, false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            return (!cancellation.IsCancellationRequested, cancellation.IsCancellationRequested);
        }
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

    /// <summary>子 process の出力の吸い上げ。上限を超えた先頭は捨てる</summary>
    private static async Task Drain(TextReader reader, StringBuilder sink)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            lock (sink)
            {
                sink.AppendLine(line);
                if (sink.Length > TailLength * 2)
                {
                    sink.Remove(0, sink.Length - TailLength);
                }
            }
        }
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
