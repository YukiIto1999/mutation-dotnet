using System.Diagnostics;
using System.Runtime.CompilerServices;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;

[assembly: InternalsVisibleTo("Mutation.Tests")]

namespace Mutation.Infrastructure.Processes;

/// <summary>対象の code を動かす子 process の起動とその終了時に行う隔離範囲の停止</summary>
internal static class ChildProcesses
{
    /// <summary>残す出力の末尾の文字数(出力がこの長さに達した時点で先頭は既に消失)</summary>
    internal const int TailLength = 8000;

    /// <summary>process の終了後に出力の吸い上げを待つ時間</summary>
    internal static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(10);

    /// <summary>dotnet host で引数を実行した終わり方の観測</summary>
    /// <param name="arguments">dotnet へ渡す引数</param>
    /// <param name="workingDirectory">作業 directory</param>
    /// <param name="limits">止める上限</param>
    /// <param name="environmentEntry">子 process だけに渡す追加の環境変数</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <param name="keep">末尾と別に全てを集める出力の行の条件</param>
    /// <returns>終わり方と出力</returns>
    public static Task<ChildExit> RunDotnetAsync(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        RunLimits limits,
        CancellationToken cancellation,
        KeyValuePair<string, string>? environmentEntry = null,
        Func<string, bool>? keep = null
    ) =>
        RunAsync(
            Command(arguments),
            workingDirectory,
            limits,
            environmentEntry,
            cancellation,
            keep
        );

    /// <summary>dotnet host と引数を並べた起動の記述</summary>
    /// <param name="arguments">dotnet へ渡す引数</param>
    /// <returns>実行 file と引数</returns>
    public static IReadOnlyList<string> Command(IReadOnlyList<string> arguments) =>
        [DotnetHost.Resolve(), .. arguments];

    /// <summary>子 process の実行と終わり方の観測</summary>
    /// <param name="command">実行 file と引数</param>
    /// <param name="workingDirectory">子の作業 directory</param>
    /// <param name="limits">子を止める上限</param>
    /// <param name="environmentEntry">子だけに渡す追加の環境変数</param>
    /// <param name="cancellation">走行の取り消し要求</param>
    /// <param name="keep">末尾と別に全てを集める出力の行の条件</param>
    /// <param name="clock">期限と出力の吸い上げの待ちを計る時計(不在なら実時間)</param>
    /// <returns>終わり方と出力</returns>
    internal static async Task<ChildExit> RunAsync(
        IReadOnlyList<string> command,
        string workingDirectory,
        RunLimits limits,
        KeyValuePair<string, string>? environmentEntry,
        CancellationToken cancellation,
        Func<string, bool>? keep = null,
        TimeProvider? clock = null
    )
    {
        var waits = clock ?? TimeProvider.System;
        var watch = Stopwatch.StartNew();
        if (cancellation.IsCancellationRequested)
        {
            return new ChildExit(null, null, true, null, "", watch.Elapsed.TotalMilliseconds);
        }

        // Linux では監視が root の終了コードを file へ記録
        // 出力の吸い上げが遅れても終了コードは保持
        // 監視の引数は他の利用者にも見えるので file を差し替えられないよう利用者だけが開ける directory に配置
        string? exits = null;
        if (OperatingSystem.IsLinux())
        {
            try
            {
                exits = Directory.CreateTempSubdirectory("mutation-child-exit-").FullName;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return NotStarted(error.Message, watch);
            }
        }

        using var process = new Process();
        try
        {
            var exitFile = exits is null ? null : Path.Combine(exits, "code");
            return
                StartFailure(process, command, workingDirectory, environmentEntry, exitFile)
                    is { } reason
                ? NotStarted(reason, watch)
                : await ObserveAsync(process, exitFile, limits, waits, keep, watch, cancellation)
                    .ConfigureAwait(false);
        }
        finally
        {
            if (exits is not null)
            {
                // 同じ一時 directory を使うテストが先に消す可能性と権限を外す可能性
                TestLeftovers.TryDiscard(exits);
            }
        }
    }

    /// <summary>起動できなかった子の終わり方</summary>
    private static ChildExit NotStarted(string reason, Stopwatch watch) =>
        new(null, null, false, reason, "", watch.Elapsed.TotalMilliseconds);

    /// <summary>
    /// 子 process の起動
    /// 起動できない理由だけを失敗として返しそれ以外の例外は通す処理
    /// </summary>
    /// <param name="process">起動する未起動の process</param>
    /// <param name="command">実行 file と引数</param>
    /// <param name="workingDirectory">子の作業 directory</param>
    /// <param name="environmentEntry">子だけに渡す追加の環境変数</param>
    /// <param name="exitFile">Linux 起動で監視が root の終了コードを書く file(それ以外は不在)</param>
    /// <returns>起動できなかった理由(起動すれば不在)</returns>
    private static string? StartFailure(
        Process process,
        IReadOnlyList<string> command,
        string workingDirectory,
        KeyValuePair<string, string>? environmentEntry,
        string? exitFile
    )
    {
        try
        {
            process.StartInfo = ChildLaunch.StartInfo(
                command,
                workingDirectory,
                environmentEntry,
                exitFile
            );
            process.Start();
            return null;
        }
        catch (Exception error)
            when (error
                    is System.ComponentModel.Win32Exception
                        or FileNotFoundException
                        or InvalidOperationException
            )
        {
            return exitFile is not null
                ? $"Linux process containment could not start via setsid: {error.Message}"
                : error.Message;
        }
    }

    /// <summary>起動した子の出力の吸い上げと終わりまでの監視と終わり方の確定</summary>
    /// <param name="process">起動済みの監視 process か直接起動した root</param>
    /// <param name="exitFile">Linux 起動で監視が root の終了コードを書く file(それ以外は不在)</param>
    /// <param name="limits">子を止める上限</param>
    /// <param name="waits">期限と出力の吸い上げの待ちを計る時計</param>
    /// <param name="keep">末尾と別に全てを集める出力の行の条件</param>
    /// <param name="watch">起動前から計る実行時間</param>
    /// <param name="cancellation">走行の取り消し要求</param>
    /// <returns>終わり方と出力</returns>
    private static async Task<ChildExit> ObserveAsync(
        Process process,
        string? exitFile,
        RunLimits limits,
        TimeProvider waits,
        Func<string, bool>? keep,
        Stopwatch watch,
        CancellationToken cancellation
    )
    {
        using var control = exitFile is not null ? process.StandardInput : null;
        var output = new OutputTail(TailLength);
        var kept = keep is null ? null : new ChildOutputLines(keep);
        var drains = Task.WhenAll(
            Drain(process.StandardOutput, output, kept),
            Drain(process.StandardError, output, kept)
        );
        var (overrun, cancelled, stopUnconfirmed, peakBytes) = await ChildWatch
            .WaitAsync(process, control, limits, waits, cancellation)
            .ConfigureAwait(false);
        // 隔離範囲の外へ移った子孫が出力を保持し得るため無期限の吸い上げは不可
        if (!stopUnconfirmed && !drains.IsCompleted)
        {
            await Task.WhenAny(drains, Task.Delay(DrainGrace, waits, CancellationToken.None))
                .ConfigureAwait(false);
        }

        var (exitCode, failure) = (stopUnconfirmed, overrun is not null || cancelled) switch
        {
            (true, _) => ((int?)null, "Could not confirm Linux process-group cleanup."),
            (_, true) => (null, null),
            _ => ReadExit(process.ExitCode, exitFile),
        };
        return new ChildExit(
            exitCode,
            overrun,
            cancelled,
            failure,
            output.Read(),
            watch.Elapsed.TotalMilliseconds,
            kept?.Complete()
        )
        {
            PeakBytes = peakBytes,
        };
    }

    /// <summary>監視が止まった後の root の終了コードの確定</summary>
    /// <param name="processExitCode">監視 process か直接起動した root の終了コード</param>
    /// <param name="exitFile">Linux 起動で監視が root の終了コードを書いた file(それ以外は不在)</param>
    /// <returns>root の終了コードか専用 group の確認失敗</returns>
    private static (int? ExitCode, string? Failure) ReadExit(int processExitCode, string? exitFile)
    {
        if (exitFile is null)
        {
            return (processExitCode, null);
        }

        if (processExitCode != LinuxChildProcess.KilledExitCode)
        {
            return (
                null,
                "Could not confirm Linux process-group cleanup (requires setsid, /bin/sh, and /proc/self/stat)."
            );
        }

        return LinuxChildProcess.ReadExitCode(exitFile) is { } observedCode
            ? (observedCode, null)
            : (null, "The Linux process supervisor did not report the root exit code.");
    }

    /// <summary>子 process の出力の上限付きの吸い上げ</summary>
    /// <param name="reader">出力を受け取る口</param>
    /// <param name="sink">両方の出力を混ぜた末尾の記録</param>
    /// <param name="kept">末尾と別に全てを集める行の記録(求めていなければ不在)</param>
    /// <returns>出力の終わりまでの吸い上げ</returns>
    /// <remarks>
    /// 専用の thread での同期読み取り
    /// thread pool の継続で読むと負荷の高い機械で pool が詰まったときに子の終了後の猶予のうちに出力の終わりまで読み切れず末尾が消失
    /// group の外へ移った子孫が出力を持ち続ける場合はその子孫が終わるか process の破棄で読み口が閉じるまで thread が残存
    /// </remarks>
    private static Task Drain(TextReader reader, OutputTail sink, ChildOutputLines? kept) =>
        Task.Factory.StartNew(
            () =>
            {
                while (reader.ReadLine() is { } line)
                {
                    kept?.Offer(line);
                    sink.Append(line);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        );
}
