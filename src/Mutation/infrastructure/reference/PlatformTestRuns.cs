using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using Mutation.Infrastructure.Processes;
using Mutation.Platform;

namespace Mutation.Infrastructure.Reference;

/// <summary>Microsoft.Testing.Platform のテスト実行体を server mode の子 process で起動し、実行体が送るテストごとの状態で結果を受ける実行</summary>
/// <remarks>
/// 結果の識別子は実行体が受け付けるテストの UID そのもので、TRX 拡張の有無と版に依らない。
/// 判定の根拠は testUpdates の通知と終了コードだけで、端末出力の文字列を読まない
/// </remarks>
internal static class PlatformTestRuns
{
    /// <summary>新規 process での一回の実行</summary>
    /// <param name="launch">MTP のテスト実行体の起動の特定</param>
    /// <param name="uids">実行するテストの UID。空なら全件</param>
    /// <param name="resultsDirectory">実行体の結果 directory</param>
    /// <param name="limits">process を止める上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>実行の観測。結果の識別子は UID</returns>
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
            var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(
                CultureInfo.InvariantCulture
            );
            string[] arguments =
            [
                "exec",
                launch.TargetPath,
                "--server",
                "--client-port",
                port,
                "--results-directory",
                resultsDirectory,
            ];
            using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.Runner);
            // 接続の壊れた実行体を期限まで待たずに止めるための取り消し。走行の取り消しとは終わり方で区別する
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
            var results = session.Events.Select(Result).OfType<NativeTestResult>().ToArray();
            return new NativeTestRun(
                Completion(
                    exit,
                    cancellation.IsCancellationRequested,
                    session.Fault,
                    results,
                    limits.Timeout
                ),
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
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>process の終わり方と server mode の観測からの終わり方の分類</summary>
    /// <remarks>server mode の実行体は、exit の通知を受けてテストの合否によらず終了コード 0 で終わる</remarks>
    /// <param name="exit">子 process の終わり方</param>
    /// <param name="cancelled">走行の取り消しを受けたか</param>
    /// <param name="fault">接続、初期化、実行の要求の異常。無ければ不在</param>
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

    /// <summary>実行体の状態一件の結果への写像。進行中の状態は結果にしない</summary>
    /// <remarks>テスト単位の時間切れと取り消しは、成功でも失敗でもない結末とする</remarks>
    /// <param name="update">実行体が送ったテスト一件の状態</param>
    /// <returns>最終状態なら結果、進行中なら不在</returns>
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

    /// <summary>実行体の接続を受け、選んだテストを一回実行させて exit を通知する</summary>
    /// <param name="listener">実行体に --client-port で教えた待ち受け</param>
    /// <param name="uids">実行するテストの UID。空なら全件</param>
    /// <param name="gone">実行体が終わっていればその様子、動いていれば不在を返す問い合わせ</param>
    /// <returns>受けた状態と、結果の外の異常</returns>
    private static (IReadOnlyList<PlatformEvent> Events, string? Fault) Session(
        TcpListener listener,
        IReadOnlyList<string> uids,
        Func<string?> gone
    )
    {
        var events = new List<PlatformEvent>();
        string? fault = null;
        try
        {
            using var channel = PlatformChannel.Accept(listener, gone);
            channel.Initialize();
            var runId = Guid.NewGuid().ToString();
            var parameters = new JsonObject { ["runId"] = runId };
            if (uids.Count > 0)
            {
                // 実行体は UID で選び、表示名は照合に使わない
                parameters["tests"] = new JsonArray([
                    .. uids.Select(uid =>
                        (JsonNode)new JsonObject { ["uid"] = uid, ["display-name"] = uid }
                    ),
                ]);
            }

            var id = channel.Request("testing/runTests", parameters);
            var reply = channel.Await(
                id,
                notification =>
                {
                    if (PlatformNodes.MatchesRequest(notification, runId))
                    {
                        events.AddRange(
                            PlatformNodes.ReadEvents(notification, includeRoster: false)
                        );
                    }
                    else
                    {
                        fault ??= "実行中の要求に属さないテストの通知を受けた";
                    }
                }
            );
            if (reply.Error is { } error)
            {
                fault ??= $"server mode でのテストの実行の要求が失敗した: {error}";
            }

            channel.Notify("exit", null);
        }
        catch (Exception exception)
            when (exception
                    is InvalidOperationException
                        or IOException
                        or SocketException
                        or JsonException
            )
        {
            fault ??= exception.Message;
        }

        return (events, fault);
    }
}
