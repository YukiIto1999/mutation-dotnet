using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Mutation.Platform;

namespace Mutation.Tests;

/// <summary>loopback で接続してくる server mode のテスト実行体の代役とそれを受理した接続</summary>
/// <remarks>
/// 送る message は先に書いて接続の buffer に溜めておき受けた message は接続の操作の後で読む手順
/// 一つの thread で順に進める処理
/// </remarks>
internal sealed class PlatformHostDouble : IDisposable
{
    /// <summary>実行体に教える待ち受け</summary>
    private readonly TcpListener listener;

    /// <summary>実行体の側の接続</summary>
    private readonly TcpClient host;

    /// <summary>実行体の側の読み書きの流れ</summary>
    private readonly NetworkStream stream;

    /// <summary>実行体が終わった様子(動いていれば不在)</summary>
    private string? gone;

    /// <summary>待ち受けを開いて実行体の側から接続し受理する手順</summary>
    public PlatformHostDouble()
    {
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        host = new TcpClient();
        host.Connect((IPEndPoint)listener.LocalEndpoint);
        stream = host.GetStream();
        Channel = PlatformChannel.Accept(listener, () => gone);
    }

    /// <summary>実行体からの接続を受理した通信路</summary>
    public PlatformChannel Channel { get; }

    /// <summary>
    /// 実行体の終了の記録
    /// 以後の終了の問い合わせに返すのは記録した終了の様子
    /// </summary>
    /// <param name="how">終わった様子</param>
    public void End(string how) => gone = how;

    /// <summary>Content-Length 枠付きの message 一件の送信</summary>
    /// <param name="json">message の JSON</param>
    public void Send(string json)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        WriteRaw(
            $"Content-Length: {payload.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n"
        );
        stream.Write(payload);
    }

    /// <summary>枠を付けない bytes の送信</summary>
    /// <param name="text">そのまま送る文字列</param>
    public void WriteRaw(string text) => stream.Write(Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// 実行体の側からの送信の終了
    /// 通信路からは接続が閉じたように見える状態
    /// </summary>
    public void CloseSending() => host.Client.Shutdown(SocketShutdown.Send);

    /// <summary>通信路が送った message 一件の受信</summary>
    /// <returns>受けた message</returns>
    public JsonDocument Receive()
    {
        var header = new StringBuilder();
        while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            header.Append((char)stream.ReadByte());
        }

        var length = int.Parse(
            header.ToString().Split(':')[1].Trim(),
            CultureInfo.InvariantCulture
        );
        var body = new byte[length];
        stream.ReadExactly(body);
        return JsonDocument.Parse(body);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Channel.Dispose();
        host.Dispose();
        listener.Stop();
    }
}
