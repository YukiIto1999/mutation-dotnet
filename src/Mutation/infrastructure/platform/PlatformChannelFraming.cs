using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mutation.Platform;

public sealed partial class PlatformChannel
{
    /// <summary>Content-Length 枠付き一 message の送信</summary>
    private void Send(JsonObject message)
    {
        var payload = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");
        stream.Write(header);
        stream.Write(payload);
        stream.Flush();
    }

    /// <summary>Content-Length 枠付き一 message の受信(届く前に実行体が終われば失敗)</summary>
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

    /// <summary>読めるものが届くか接続が閉じるまでの待機(その間に実行体が終われば失敗)</summary>
    /// <remarks>
    /// 実行体が接続を閉じずに終わっても待ち続けないための見張り
    /// 届いた分は実行体の終了の後でも先に読む対象
    /// </remarks>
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
