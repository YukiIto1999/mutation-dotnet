using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutation.Platform;

namespace Mutation.Worker;

/// <summary>テスト実行体の entry point を自 process の専用 thread で server mode として起動し選んだテストを実行する一回の session</summary>
/// <remarks>
/// 判定の根拠は終了コードでなく server が node ごとに送る実行状態
/// 接続・初期化・実行の要求のどれかが失敗するか実行体が終わらなければその旨を異常として返す処理
/// </remarks>
public static class PlatformSession
{
    /// <summary>exit の通知の後に実行体の entry point が戻るまで待つ上限</summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(60);

    /// <summary>選んだテストの server mode での実行</summary>
    /// <remarks>
    /// 最初の失敗で打ち切るときは実行体の fail-fast の引数でなく失敗の状態を受け取った後の $/cancelRequest による停止
    /// 理由は fail-fast の引数では session ごと取り消して失敗の状態を送らないことがあり打ち切りの根拠を失うため
    /// </remarks>
    /// <param name="entryPoint">テスト実行体の entry point</param>
    /// <param name="arguments">server mode の指定の後ろに付ける引数</param>
    /// <param name="tests">選択するテスト(全件走査では不在)</param>
    /// <param name="stopAtFirstFailure">最初の失敗の状態を受け取ったら残りを取り消すか</param>
    /// <returns>実行体が送った node ごとの状態とテスト結果の外の異常</returns>
    public static PlatformRun Run(
        MethodInfo entryPoint,
        IReadOnlyList<string> arguments,
        IReadOnlyList<DiscoveredTest>? tests,
        bool stopAtFirstFailure
    ) => Run(entryPoint, arguments, tests, stopAtFirstFailure, null);

    internal static PlatformRun Run(
        MethodInfo entryPoint,
        IReadOnlyList<string> arguments,
        IReadOnlyList<DiscoveredTest>? tests,
        bool stopAtFirstFailure,
        PlatformMatrixStream? stream
    )
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new ServerThread(
            entryPoint,
            [
                "--server",
                "--client-port",
                port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                .. arguments,
            ]
        );
        var events = new List<PlatformEvent>();
        var faults = new List<string>();
        try
        {
            using var channel = PlatformChannel.Accept(listener, server.Gone);
            channel.Initialize();
            Execute(channel, tests, stopAtFirstFailure, events, faults, stream);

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
            faults.Add(exception.Message);
            stream?.Fault(exception.Message);
        }
        finally
        {
            listener.Stop();
        }

        var ended = server.Join(ShutdownTimeout);
        if (!ended)
        {
            faults.Add("テスト実行体が server mode の終了の通知の後も終わらない");
        }
        else if (server.Fault is { } fault)
        {
            faults.Add(
                $"テスト実行体が例外で終わった: {fault.GetType().FullName}: {fault.Message}"
            );
        }
        else if (tests is null && server.ExitCode is not (null or 0))
        {
            faults.Add($"platform server exited abnormally: {server.ExitCode}");
        }

        return new PlatformRun(events, faults, Stuck: !ended) { ExitCode = server.ExitCode };
    }

    /// <summary>一回の要求に属する実行通知の受理</summary>
    /// <param name="channel">初期化済みの接続</param>
    /// <param name="tests">選択したテスト(全件走査では不在)</param>
    /// <param name="stopAtFirstFailure">失敗の通知を受けた要求の打ち切り</param>
    /// <param name="events">実行時のテスト通知の記録先</param>
    /// <param name="faults">判定に使えない応答の記録先</param>
    /// <param name="stream">全件行列を要求した隔離実行の途中報告先</param>
    private static void Execute(
        PlatformChannel channel,
        IReadOnlyList<DiscoveredTest>? tests,
        bool stopAtFirstFailure,
        List<PlatformEvent> events,
        List<string> faults,
        PlatformMatrixStream? stream
    )
    {
        var runId = Guid.NewGuid().ToString();
        var parameters = new JsonObject { ["runId"] = runId };
        if (tests is not null)
        {
            var selection = new JsonArray();
            foreach (var test in tests)
            {
                selection.Add(
                    new JsonObject { ["uid"] = test.Uid, ["display-name"] = test.DisplayName }
                );
            }
            parameters["tests"] = selection;
        }
        var id = channel.Request("testing/runTests", parameters);
        var canceled = false;
        var reply = channel.Await(id, Receive);
        if (reply.Error is { } error && !(canceled && IsCancellation(error)))
        {
            faults.Add($"server mode でのテストの実行の要求が失敗した: {error}");
            stream?.Fault(faults[^1]);
        }

        void Receive(JsonElement notification)
        {
            if (!PlatformNodes.MatchesRequest(notification, runId))
            {
                faults.Add("test update does not belong to the active platform run");
                stream?.Fault(faults[^1]);
                return;
            }
            var start = events.Count;
            foreach (
                var update in PlatformNodes.ReadEvents(notification, includeRoster: tests is null)
            )
            {
                events.Add(update);
                if (stopAtFirstFailure && !canceled && update.IsFailure)
                {
                    channel.Notify("$/cancelRequest", new JsonObject { ["id"] = id });
                    canceled = true;
                }
            }
            stream?.Frame(events, start);
        }
    }

    /// <summary>打ち切りを要求した実行への取り消し応答の判別</summary>
    /// <param name="error">JSON-RPC の error object</param>
    /// <returns>要求取り消しを表す error code なら真</returns>
    private static bool IsCancellation(string error)
    {
        using var document = JsonDocument.Parse(error);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("code", out var code)
            && code.ValueKind == JsonValueKind.Number
            && code.TryGetInt32(out var value)
            && value == -32800;
    }

    /// <summary>entry point を走らせる専用 thread</summary>
    private sealed class ServerThread
    {
        /// <summary>entry point を走らせる thread</summary>
        private readonly Thread thread;

        /// <summary>
        /// entry point の戻り値
        /// 戻る前と int を返さない entry point では不在
        /// </summary>
        public int? ExitCode { get; private set; }

        /// <summary>entry point の起動</summary>
        public ServerThread(MethodInfo entryPoint, string[] arguments)
        {
            thread = new Thread(() =>
            {
                try
                {
                    ExitCode = entryPoint.Invoke(null, [arguments]) as int?;
                }
                catch (TargetInvocationException exception)
                {
                    Fault = exception.InnerException ?? exception;
                }
            })
            {
                IsBackground = true,
                Name = "mtp-server",
            };
            thread.Start();
        }

        /// <summary>entry point が投げた例外(戻ったか動いている間は不在)</summary>
        public Exception? Fault { get; private set; }

        /// <summary>entry point が戻っていればその様子(動いていれば不在)</summary>
        /// <returns>終了コードか例外の記述</returns>
        public string? Gone()
        {
            if (thread.IsAlive)
            {
                return null;
            }

            return Fault is { } fault
                ? $"{fault.GetType().FullName}: {fault.Message}"
                : $"exit code {ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(none)"}";
        }

        /// <summary>entry point が戻るまでの待機</summary>
        /// <returns>時間内に戻れば真</returns>
        public bool Join(TimeSpan timeout) => thread.Join(timeout);
    }
}

/// <summary>server mode の一 session の観測</summary>
/// <param name="Events">観測順の node ごとの実行状態</param>
/// <param name="Faults">テスト結果の外の異常</param>
/// <param name="Stuck">実行体の entry point が戻らず自 process に残っているかを示す値</param>
public sealed record PlatformRun(
    IReadOnlyList<PlatformEvent> Events,
    IReadOnlyList<string> Faults,
    bool Stuck
)
{
    /// <summary>テスト通知とは別に得た server の終了コード</summary>
    internal int? ExitCode { get; init; }
}
