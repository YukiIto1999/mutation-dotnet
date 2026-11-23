using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mutation.Worker;

/// <summary>テスト実行体の entry point を自 process の専用 thread で server mode として起動し、選んだテストを実行する一回の session</summary>
/// <remarks>
/// 判定の根拠は終了コードでなく、server が node ごとに送る実行状態である
/// 接続、初期化、実行の要求のどれかが失敗するか、実行体が終わらなければ、その旨を異常として返す
/// </remarks>
public static class PlatformSession
{
    /// <summary>exit の通知の後、実行体の entry point が戻るまで待つ上限</summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(60);

    /// <summary>選んだテストの server mode での実行</summary>
    /// <remarks>
    /// 最初の失敗で打ち切るときは、実行体の fail-fast の引数でなく、失敗の状態を受け取った後の $/cancelRequest で止める
    /// fail-fast の引数は session ごと取り消して失敗の状態を送らないことがあり、打ち切りの根拠を失うため
    /// </remarks>
    /// <param name="entryPoint">テスト実行体の entry point</param>
    /// <param name="arguments">server mode の指定の後ろに付ける引数</param>
    /// <param name="tests">実行するテスト</param>
    /// <param name="stopAtFirstFailure">最初の失敗の状態を受け取ったら残りを取り消すか</param>
    /// <returns>実行体が送った node ごとの状態と、テスト結果の外の異常</returns>
    public static PlatformRun Run(
        MethodInfo entryPoint,
        IReadOnlyList<string> arguments,
        IReadOnlyList<DiscoveredTest> tests,
        bool stopAtFirstFailure
    )
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new ServerThread(entryPoint, ["--server", "--client-port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), .. arguments]);
        var events = new List<PlatformEvent>();
        var faults = new List<string>();
        try
        {
            using var channel = PlatformChannel.Accept(listener, server.Gone);
            channel.Initialize();
            var selection = new JsonArray(
                tests.Select(t => (JsonNode)new JsonObject { ["uid"] = t.Uid, ["display-name"] = t.DisplayName }).ToArray()
            );
            var id = channel.Request(
                "testing/runTests",
                new JsonObject { ["runId"] = Guid.NewGuid().ToString(), ["tests"] = selection }
            );
            var canceled = false;
            var reply = channel.Await(
                id,
                notification =>
                {
                    var received = PlatformNodes.Events(notification);
                    events.AddRange(received);
                    if (stopAtFirstFailure && !canceled && received.Any(e => e.IsFailure))
                    {
                        channel.Notify("$/cancelRequest", new JsonObject { ["id"] = id });
                        canceled = true;
                    }
                }
            );
            // 自ら取り消した要求の error 応答は、失敗の状態を受け取った後の打ち切りであり異常ではない
            if (reply.Error is { } error && !canceled)
            {
                faults.Add($"server mode でのテストの実行の要求が失敗した: {error}");
            }

            channel.Notify("exit", null);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or SocketException or JsonException)
        {
            faults.Add(exception.Message);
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
            faults.Add($"テスト実行体が例外で終わった: {fault.GetType().FullName}: {fault.Message}");
        }

        return new PlatformRun(events, faults, Stuck: !ended);
    }

    /// <summary>entry point を走らせる専用 thread</summary>
    private sealed class ServerThread
    {
        /// <summary>entry point を走らせる thread</summary>
        private readonly Thread thread;

        /// <summary>entry point の戻り値。戻る前と、int を返さない entry point では不在</summary>
        private int? exitCode;

        /// <summary>entry point の起動</summary>
        public ServerThread(MethodInfo entryPoint, string[] arguments)
        {
            thread = new Thread(() =>
            {
                try
                {
                    exitCode = entryPoint.Invoke(null, [arguments]) as int?;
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

        /// <summary>entry point が投げた例外。戻ったか動いている間は不在</summary>
        public Exception? Fault { get; private set; }

        /// <summary>entry point が戻っていればその様子、動いていれば不在</summary>
        /// <returns>終了コードか例外の記述</returns>
        public string? Gone()
        {
            if (thread.IsAlive)
            {
                return null;
            }

            return Fault is { } fault ? $"{fault.GetType().FullName}: {fault.Message}" : $"exit code {exitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(none)"}";
        }

        /// <summary>entry point が戻るまでの待機</summary>
        /// <returns>時間内に戻れば真</returns>
        public bool Join(TimeSpan timeout) => thread.Join(timeout);
    }
}

/// <summary>server mode の一 session の観測</summary>
/// <param name="Events">観測順の node ごとの実行状態</param>
/// <param name="Faults">テスト結果の外の異常</param>
/// <param name="Stuck">実行体の entry point が戻らず、自 process に残っているか</param>
public sealed record PlatformRun(IReadOnlyList<PlatformEvent> Events, IReadOnlyList<string> Faults, bool Stuck);

/// <summary>server mode の testUpdates が伝えたテスト一件の実行状態</summary>
/// <param name="Uid">テストの一意識別子</param>
/// <param name="DisplayName">テストの表示名</param>
/// <param name="State">実行状態。in-progress / passed / skipped / failed / timed-out / error / canceled</param>
/// <param name="Detail">失敗の message と stack trace。なければ空</param>
public sealed record PlatformEvent(string Uid, string DisplayName, string State, string Detail)
{
    /// <summary>テストの失敗を表す状態か。error はテスト内の例外、timed-out はテスト単位の時間切れ</summary>
    public bool IsFailure => State is "failed" or "error" or "timed-out";
}

/// <summary>server mode の testUpdates 通知からの node の取り出し</summary>
public static class PlatformNodes
{
    /// <summary>testUpdates 通知一件の node の列。他の通知なら空</summary>
    /// <param name="notification">通知の message 全体</param>
    /// <returns>変化を伝えた node</returns>
    public static IEnumerable<JsonElement> Of(JsonElement notification)
    {
        if (!notification.TryGetProperty("method", out var method)
            || method.GetString() != "testing/testUpdates/tests"
            || !notification.TryGetProperty("params", out var parameters)
            || !parameters.TryGetProperty("changes", out var changes)
            || changes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return changes
            .EnumerateArray()
            .Where(change => change.TryGetProperty("node", out _))
            .Select(change => change.GetProperty("node").Clone())
            .ToArray();
    }

    /// <summary>testUpdates 通知一件からのテストの実行状態の取り出し</summary>
    /// <remarks>group の node、発見だけの状態、後の再試行に置き換えられた結果は除く</remarks>
    /// <param name="notification">通知の message 全体</param>
    /// <returns>テストの実行状態の観測順の列</returns>
    public static IReadOnlyList<PlatformEvent> Events(JsonElement notification)
    {
        var events = new List<PlatformEvent>();
        foreach (var node in Of(notification))
        {
            if (Text(node, "node-type") == "group"
                || Text(node, "execution-state") is not { } state
                || state == "discovered"
                || PlatformChannel.IsTrue(node, "retry.is-superseded"))
            {
                continue;
            }

            var detail = string.Join('\n', new[] { Text(node, "error.message"), Text(node, "error.stacktrace") }.OfType<string>());
            events.Add(new PlatformEvent(Text(node, "uid") ?? "", Text(node, "display-name") ?? "", state, detail));
        }

        return events;
    }

    /// <summary>node の文字列 property。なければ不在</summary>
    private static string? Text(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
