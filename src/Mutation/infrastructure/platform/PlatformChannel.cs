using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mutation.Platform;

/// <summary>Microsoft.Testing.Platform の server mode のテスト実行体との、Content-Length 枠付き JSON-RPC の一接続</summary>
public sealed class PlatformChannel : IDisposable
{
    /// <summary>実行体が接続してくるまで待つ上限</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    /// <summary>実行体の終了を確かめる間隔</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>受理した接続</summary>
    private readonly TcpClient client;

    /// <summary>接続の読み書きの流れ</summary>
    private readonly NetworkStream stream;

    /// <summary>実行体が終わっていればその様子、動いていれば不在を返す問い合わせ</summary>
    private readonly Func<string?> serverGone;

    /// <summary>最後に送った要求の id</summary>
    private int lastId;

    private PlatformChannel(TcpClient client, Func<string?> serverGone)
    {
        this.client = client;
        client.NoDelay = true;
        this.serverGone = serverGone;
        stream = client.GetStream();
    }

    /// <summary>実行体からの接続の受理。実行体が先に終わるか、時間内に来なければ失敗</summary>
    /// <param name="listener">実行体に --client-port で教えた待ち受け</param>
    /// <param name="serverGone">実行体が終わっていればその様子、動いていれば不在を返す問い合わせ</param>
    /// <returns>受理した接続</returns>
    public static PlatformChannel Accept(TcpListener listener, Func<string?> serverGone)
    {
        var deadline = DateTime.UtcNow + ConnectTimeout;
        while (!listener.Server.Poll(PollInterval, SelectMode.SelectRead))
        {
            if (serverGone() is { } gone)
            {
                throw new InvalidOperationException(
                    $"テスト実行体が server mode で接続する前に終わった: {gone}"
                );
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new InvalidOperationException("テスト実行体が server mode で接続してこない");
            }
        }

        return new PlatformChannel(listener.AcceptTcpClient(), serverGone);
    }

    /// <summary>initialize の握手と、実行体の testing の能力の取得</summary>
    /// <remarks>受け身の controller 接続はテストの発見も実行も受け付けないため、その接続なら失敗させる</remarks>
    /// <returns>初期化応答の capabilities.testing</returns>
    public JsonElement Initialize()
    {
        var id = Request(
            "initialize",
            new JsonObject
            {
                ["processId"] = Environment.ProcessId,
                ["clientInfo"] = new JsonObject
                {
                    ["name"] = "mutation-dotnet",
                    ["version"] = "1.0",
                },
                ["capabilities"] = new JsonObject
                {
                    ["testing"] = new JsonObject { ["debuggerProvider"] = false },
                },
            }
        );
        var reply = Await(id, _ => { });
        if (reply.Error is { } error)
        {
            throw new InvalidOperationException($"server mode の初期化が失敗した: {error}");
        }

        if (
            reply.Result is not { } result
            || !result.TryGetProperty("capabilities", out var capabilities)
            || !capabilities.TryGetProperty("testing", out var testing)
        )
        {
            throw new InvalidOperationException("server mode の初期化応答に testing の能力がない");
        }

        if (IsTrue(testing, "multipleConnectionProvider"))
        {
            throw new InvalidOperationException(
                "server mode の接続が受け身の controller で、テストの発見も実行も求められない"
            );
        }

        return testing.Clone();
    }

    /// <summary>JSON の object の真偽値の property が真か</summary>
    /// <param name="element">調べる object</param>
    /// <param name="name">property の名前</param>
    /// <returns>property があって真なら真</returns>
    public static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>要求の送信</summary>
    /// <param name="method">要求の method</param>
    /// <param name="parameters">要求の params</param>
    /// <returns>応答の照合に使う id</returns>
    public int Request(string method, JsonObject parameters)
    {
        var id = ++lastId;
        Send(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters,
            }
        );
        return id;
    }

    /// <summary>通知の送信</summary>
    /// <param name="method">通知の method</param>
    /// <param name="parameters">通知の params。なければ不在</param>
    public void Notify(string method, JsonObject? parameters)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        Send(message);
    }

    /// <summary>指定 id の応答までの読み進め。途中の通知は受け口へ渡し、実行体からの要求は未対応として断る</summary>
    /// <param name="id">待つ応答の id</param>
    /// <param name="onNotification">通知一件ごとに呼ぶ受け口。通知の message 全体を受け取る</param>
    /// <returns>応答の result か error</returns>
    public RpcReply Await(int id, Action<JsonElement> onNotification)
    {
        while (true)
        {
            using var message = ReadMessage();
            var root = message.RootElement;
            var hasMethod = root.TryGetProperty("method", out _);
            var hasId = root.TryGetProperty("id", out var gotId);
            if (hasMethod && hasId)
            {
                Decline(gotId);
                continue;
            }

            if (hasMethod)
            {
                onNotification(root);
                continue;
            }

            if (
                !hasId
                || gotId.ValueKind != JsonValueKind.Number
                || !gotId.TryGetInt32(out var number)
                || number != id
            )
            {
                continue;
            }

            if (root.TryGetProperty("error", out var error))
            {
                return new RpcReply(null, error.GetRawText());
            }

            return new RpcReply(
                root.TryGetProperty("result", out var result) ? result.Clone() : null,
                null
            );
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        stream.Dispose();
        client.Dispose();
    }

    /// <summary>実行体からの要求への、method 未対応の error 応答</summary>
    private void Decline(JsonElement id) =>
        Send(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = JsonNode.Parse(id.GetRawText()),
                ["error"] = new JsonObject
                {
                    ["code"] = -32601,
                    ["message"] = "mutation-dotnet does not handle this request",
                },
            }
        );

    /// <summary>Content-Length 枠付き一 message の送信</summary>
    private void Send(JsonObject message)
    {
        var payload = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");
        stream.Write(header);
        stream.Write(payload);
        stream.Flush();
    }

    /// <summary>Content-Length 枠付き一 message の受信。届く前に実行体が終われば失敗</summary>
    private JsonDocument ReadMessage()
    {
        WaitReadable();
        var header = new List<byte>();
        while (!EndsWithBlankLine(header))
        {
            var read = stream.ReadByte();
            if (read < 0)
            {
                throw new InvalidOperationException("server mode の接続が途中で閉じた");
            }

            header.Add((byte)read);
        }

        var text = Encoding.ASCII.GetString(header.ToArray());
        var lengthLine =
            text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(l =>
                    l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                )
            ?? throw new InvalidOperationException(
                "server mode の message に Content-Length がない"
            );
        var length = int.Parse(lengthLine.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
        var body = new byte[length];
        stream.ReadExactly(body);
        return JsonDocument.Parse(body);
    }

    /// <summary>読めるものが届くか接続が閉じるまでの待機。その間に実行体が終われば失敗</summary>
    /// <remarks>実行体が接続を閉じずに終わっても待ち続けないための見張り。届いた分は終了の後でも先に読む</remarks>
    private void WaitReadable()
    {
        while (!client.Client.Poll(PollInterval, SelectMode.SelectRead))
        {
            if (serverGone() is { } gone)
            {
                throw new InvalidOperationException($"テスト実行体が応答の途中で終わった: {gone}");
            }
        }
    }

    /// <summary>header 部の終端(空行)に達したかの判定</summary>
    private static bool EndsWithBlankLine(List<byte> header) =>
        header.Count >= 4
        && header[^4] == (byte)'\r'
        && header[^3] == (byte)'\n'
        && header[^2] == (byte)'\r'
        && header[^1] == (byte)'\n';
}

/// <summary>JSON-RPC の要求への応答</summary>
/// <param name="Result">成功時の result。result のない成功では不在</param>
/// <param name="Error">失敗時の error の JSON 文字列。成功なら不在</param>
public sealed record RpcReply(JsonElement? Result, string? Error);
