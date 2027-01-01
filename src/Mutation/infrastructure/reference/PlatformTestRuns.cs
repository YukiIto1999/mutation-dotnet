using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using Mutation.Infrastructure.Processes;
using Mutation.Platform;

namespace Mutation.Infrastructure.Reference;

/// <summary>Microsoft.Testing.Platform のテスト実行体を server mode の子 process で起動して実行体が送るテストごとの状態で結果を受ける実行</summary>
/// <remarks>
/// 結果の識別子は実行体が受け付けるテストの UID そのもの(TRX 拡張の有無と版に非依存)
/// testUpdates の通知と終了コードだけを根拠とし端末出力の文字列を読まない判定
/// </remarks>
internal static partial class PlatformTestRuns
{
    /// <summary>新規 process での一回の実行</summary>
    /// <param name="launch">MTP のテスト実行体の起動の特定</param>
    /// <param name="uids">実行するテストの UID(空なら全件)</param>
    /// <param name="resultsDirectory">実行体の結果 directory</param>
    /// <param name="limits">process を止める上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>実行の観測(結果の識別子は UID)</returns>
    public static async Task<NativeTestRun> RunAsync(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids,
        string resultsDirectory,
        RunLimits limits,
        CancellationToken cancellation
    )
    {
        Directory.CreateDirectory(resultsDirectory);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var arguments = Arguments(launch, listener, resultsDirectory);
            using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.Runner);
            // 接続の壊れた実行体を期限まで待たずに止めるための取り消し
            // 実行体を止めるための取り消しと走行の取り消しは終わり方で区別
            using var abandon = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var child = ChildProcesses.RunDotnetAsync(
                arguments,
                Path.GetDirectoryName(launch.TargetPath)!,
                limits,
                abandon.Token,
                pipes?.EnvironmentEntry
            );
            var session = await Task.Run(
                    () =>
                        Session(
                            listener,
                            uids,
                            () => child.IsCompleted ? "テスト実行体が終わった" : null
                        ),
                    CancellationToken.None
                )
                .ConfigureAwait(false);
            if (session.Fault is not null)
            {
                await abandon.CancelAsync().ConfigureAwait(false);
            }

            var exit = await child.ConfigureAwait(false);
            return Observed(exit, session.Events, session.Fault, arguments, limits, cancellation);
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>実行体を server mode で起動して待ち受けへ接続させる dotnet の引数</summary>
    /// <param name="launch">MTP のテスト実行体の起動の特定</param>
    /// <param name="listener">開始済みの待ち受け</param>
    /// <param name="resultsDirectory">実行体の結果 directory</param>
    /// <returns>dotnet exec へ渡す引数</returns>
    private static string[] Arguments(
        NativeTestLaunch launch,
        TcpListener listener,
        string resultsDirectory
    )
    {
        var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        return
        [
            "exec",
            launch.TargetPath,
            "--server",
            "--client-port",
            port,
            "--results-directory",
            resultsDirectory,
        ];
    }

    /// <summary>実行体の終わり方と受けた状態からの実行の観測</summary>
    /// <param name="exit">子 process の終わり方</param>
    /// <param name="events">実行体から受けた状態</param>
    /// <param name="fault">接続・初期化・実行の要求の異常(無ければ不在)</param>
    /// <param name="arguments">dotnet へ渡した引数</param>
    /// <param name="limits">process を止める上限</param>
    /// <param name="cancellation">走行の取り消しの要求</param>
    /// <returns>実行の観測(結果の識別子は UID)</returns>
    private static NativeTestRun Observed(
        ChildExit exit,
        IReadOnlyList<PlatformEvent> events,
        string? fault,
        string[] arguments,
        RunLimits limits,
        CancellationToken cancellation
    )
    {
        var results = events.Select(Result).OfType<NativeTestResult>().ToArray();
        return new NativeTestRun(
            Completion(exit, cancellation.IsCancellationRequested, fault, results, limits.Timeout),
            results,
            exit.ExitCode,
            ChildProcesses.Command(arguments),
            null,
            exit.OutputTail,
            exit.ElapsedMs
        )
        {
            PeakBytes = exit.PeakBytes,
        };
    }

    /// <summary>process の終わり方と server mode の観測からの終わり方の分類</summary>
    /// <remarks>server mode の実行体は exit の通知を受けるとテストの合否によらず終了コード 0 で終了</remarks>
    /// <param name="exit">子 process の終わり方</param>
    /// <param name="cancelled">走行の取り消しを受けたか</param>
    /// <param name="fault">接続・初期化・実行の要求の異常(無ければ不在)</param>
    /// <param name="results">最終状態に達したテストの結果</param>
    /// <param name="timeout">期限</param>
    /// <returns>終わり方</returns>
    internal static NativeTestCompletion Completion(
        ChildExit exit,
        bool cancelled,
        string? fault,
        IReadOnlyList<NativeTestResult> results,
        TimeSpan timeout
    ) =>
        exit switch
        {
            _ when cancelled => new NativeTestCompletion.Cancelled(),
            { Overrun: Overrun.Deadline } => new NativeTestCompletion.TimedOut(
                timeout.TotalSeconds
            ),
            { Overrun: Overrun.Memory exceeded } => new NativeTestCompletion.MemoryExceeded(
                exceeded.LimitBytes
            ),
            { StartFailure: { } reason } => new NativeTestCompletion.Abnormal(
                $"起動できない: {reason}"
            ),
            _ when fault is not null => new NativeTestCompletion.Abnormal(fault),
            { ExitCode: not 0 } => new NativeTestCompletion.Abnormal(
                $"server mode の実行体が終了コード {exit.ExitCode} で終わった"
            ),
            _ when results.FirstOrDefault(result => result.Outcome == NativeTestOutcome.Abnormal)
                    is { } stopped => new NativeTestCompletion.Abnormal(
                $"テスト {stopped.TestId} が {stopped.RawOutcome} で終わった"
            ),
            _ when results.Any(result => result.Outcome == NativeTestOutcome.Failed) =>
                new NativeTestCompletion.TestsFailed(0),
            _ => new NativeTestCompletion.Passed(),
        };

    /// <summary>実行体の状態一件から結果への写像(進行中の状態は結果から除外)</summary>
    /// <remarks>テスト単位の時間切れと取り消しは成功でも失敗でもない結末</remarks>
    /// <param name="update">実行体が送ったテスト一件の状態</param>
    /// <returns>最終状態なら結果(進行中なら不在)</returns>
    internal static NativeTestResult? Result(PlatformEvent update) =>
        update.State switch
        {
            "in-progress" => null,
            "passed" => new NativeTestResult(
                update.Uid,
                update.DisplayName,
                NativeTestOutcome.Passed,
                update.State
            ),
            "failed" or "error" => new NativeTestResult(
                update.Uid,
                update.DisplayName,
                NativeTestOutcome.Failed,
                update.State
            ),
            "skipped" => new NativeTestResult(
                update.Uid,
                update.DisplayName,
                NativeTestOutcome.Skipped,
                update.State
            ),
            _ => new NativeTestResult(
                update.Uid,
                update.DisplayName,
                NativeTestOutcome.Abnormal,
                update.State
            ),
        };
}
