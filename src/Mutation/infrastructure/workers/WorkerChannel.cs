using System.Net.Sockets;
using System.Text;
using Mutation.Application;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Workers;

/// <summary>CLI と worker 一つが一行の JSON を交わす双方向の接続</summary>
/// <remarks>
/// worker の側の端は worker が接続して初めてでき、CLI の process は持たない。
/// 端を継承で渡すと、同じ時に起動した別の子 process も、テストのコードが起動したまま残す process も同じ端を持つ。
/// そのため worker が落ちても接続が閉じず、異常終了が期限切れに見える
/// </remarks>
internal sealed class WorkerChannel : IDisposable
{
    /// <summary>socket の名前を足しても、Linux の 108 byte と macOS の 104 byte の上限に収まる directory の path の長さ</summary>
    private const int MaxDirectoryBytes = 100;

    /// <summary>この接続だけが使う directory</summary>
    private readonly string directory = SocketDirectory.Create("mutation-worker", MaxDirectoryBytes);

    /// <summary>worker の接続を待つ口</summary>
    private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    /// <summary>接続した worker との通信路。接続を受けるまでは不在</summary>
    private NetworkStream? stream;

    /// <summary>応答の読み取り口。接続を受けるまでは不在</summary>
    private StreamReader? responses;

    /// <summary>worker が起動してすぐ接続できる口の用意</summary>
    public WorkerChannel()
    {
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(Address));
            listener.Listen(1);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>worker に渡す接続先の path</summary>
    public string Address => Path.Combine(directory, "w");

    /// <summary>worker の接続を受けたか</summary>
    public bool Connected => stream is not null;

    /// <summary>一行の要求の送信と、次の一行の応答の受信。最初の要求では worker の接続から待つ</summary>
    /// <param name="request">改行を含まない要求</param>
    /// <returns>応答の一行。worker が接続せずに終わったか、応答の前に接続を閉じたら不在</returns>
    /// <exception cref="IOException">接続を閉じた worker への送信</exception>
    public async Task<string?> ExchangeAsync(string request)
    {
        var connection = stream ?? await AcceptAsync().ConfigureAwait(false);
        if (connection is null)
        {
            return null;
        }

        await connection.WriteAsync(Encoding.UTF8.GetBytes(request + "\n")).ConfigureAwait(false);
        return await ReadAsync().ConfigureAwait(false);
    }

    /// <summary>同じ要求への次の一行の応答の受信</summary>
    /// <returns>応答の一行。worker が接続を閉じたら不在</returns>
    public Task<string?> ReadAsync() => responses!.ReadLineAsync();

    /// <summary>これ以上要求が無いことを worker に伝える、送信の向きだけの終端</summary>
    public void CloseRequests()
    {
        try
        {
            stream?.Socket.Shutdown(SocketShutdown.Send);
        }
        catch (SocketException)
        {
            // 既に接続を閉じた worker には、終端を伝える相手がいない
        }
    }

    /// <summary>接続を待つ口を閉じ、待っている要求を終える。接続を受けた後の通信は続く</summary>
    public void Abandon()
    {
        listener.Dispose();
        _ = TestLeftovers.TryDiscard(directory);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Abandon();
        responses?.Dispose();
        stream?.Dispose();
    }

    /// <summary>worker の接続を受ける。接続の前に口を閉じたら不在</summary>
    private async Task<NetworkStream?> AcceptAsync()
    {
        try
        {
            stream = new NetworkStream(await listener.AcceptAsync().ConfigureAwait(false), ownsSocket: true);
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            return null;
        }

        responses = new StreamReader(stream, Encoding.UTF8);
        Abandon();
        return stream;
    }
}
