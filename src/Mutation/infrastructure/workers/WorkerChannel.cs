using System.Net.Sockets;
using System.Text;
using Mutation.Application;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Workers;

/// <summary>CLI と worker 一つが一行の JSON を交わす双方向の接続</summary>
/// <remarks>
/// worker の側の端は worker が接続して初めてできる端で CLI の process が持たないもの
/// 端を継承で渡すと同じ時に起動した別の子 process もテストのコードが起動したまま残す process も同じ端を持つ状態
/// そのため worker が落ちても接続が閉じず異常終了が期限切れに見える状態
/// </remarks>
internal sealed class WorkerChannel : IDisposable
{
    /// <summary>socket の名前を足しても Linux の 108 byte と macOS の 104 byte の上限に収まる directory の path の長さ</summary>
    private const int MaxDirectoryBytes = 100;

    /// <summary>
    /// worker の接続を待つ口
    /// directory より先に口を作り口を作れなかったときに消す人のいない directory を残さない手順
    /// </summary>
    private readonly Socket listener = new(
        AddressFamily.Unix,
        SocketType.Stream,
        ProtocolType.Unspecified
    );

    /// <summary>この接続だけが使う directory</summary>
    private readonly string directory = SocketDirectory.Create(
        "mutation-worker",
        MaxDirectoryBytes
    );

    /// <summary>worker の接続の受け入れ(接続の前に口を閉じたら不在)</summary>
    private readonly Task<Connection?> accepted;

    /// <summary>受けた接続(まだ接続が無ければ不在)</summary>
    private volatile Connection? connected;

    /// <summary>接続を待つのをやめたか</summary>
    private volatile bool abandoned;

    /// <summary>worker が起動してすぐ接続できる口の用意と受け入れの開始</summary>
    public WorkerChannel()
    {
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(Address));
            listener.Listen(1);
        }
        catch
        {
            Abandon();
            throw;
        }

        accepted = AcceptAsync();
    }

    /// <summary>worker に渡す接続先の path</summary>
    public string Address => Path.Combine(directory, "w");

    /// <summary>worker の接続を受けたか</summary>
    public bool Connected => connected is not null;

    /// <summary>
    /// 一行の要求の送信と次の一行の応答の受信
    /// 最初の要求では worker の接続から待つ手順
    /// </summary>
    /// <param name="request">改行を含まない要求</param>
    /// <returns>
    /// 応答の一行
    /// worker が接続せずに終わったか応答の前に接続を閉じたら不在
    /// </returns>
    /// <exception cref="IOException">接続を閉じた worker への送信</exception>
    /// <exception cref="SocketException">CLI の側の資源の不足などによる接続の受け入れの失敗</exception>
    public async Task<string?> ExchangeAsync(string request)
    {
        if (await accepted.ConfigureAwait(false) is not { } connection)
        {
            return null;
        }

        await connection
            .Stream.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"))
            .ConfigureAwait(false);
        return await connection.Responses.ReadLineAsync().ConfigureAwait(false);
    }

    /// <summary>応答を一行受けた要求に対する次の一行の応答の受信</summary>
    /// <returns>応答の一行(worker が接続を閉じたら不在)</returns>
    public async Task<string?> ReadAsync() =>
        await (await accepted.ConfigureAwait(false))!
            .Responses.ReadLineAsync()
            .ConfigureAwait(false);

    /// <summary>これ以上要求が無いことを worker に伝える送信の向きだけの終端</summary>
    public void CloseRequests()
    {
        try
        {
            connected?.Stream.Socket.Shutdown(SocketShutdown.Send);
        }
        catch (SocketException)
        {
            // 既に接続を閉じた worker には終端を伝える相手が不在
        }
    }

    /// <summary>
    /// 接続を待つ口を閉じて待っている要求を終える処理
    /// 接続を受けた後の通信は継続
    /// </summary>
    public void Abandon()
    {
        abandoned = true;
        listener.Dispose();
        _ = TestLeftovers.TryDiscard(directory);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Abandon();
        _ = ReleaseAsync();
    }

    /// <summary>worker の接続を一つだけ受ける処理</summary>
    private async Task<Connection?> AcceptAsync()
    {
        try
        {
            var stream = new NetworkStream(
                await listener.AcceptAsync().ConfigureAwait(false),
                ownsSocket: true
            );
            return connected = new Connection(stream, new StreamReader(stream, Encoding.UTF8));
        }
        catch (SocketException) when (abandoned)
        {
            return null;
        }
        finally
        {
            Abandon();
        }
    }

    /// <summary>
    /// 受けた接続の解放
    /// 破棄と行き違いに受けた接続も受け終えたところで解放
    /// </summary>
    private async Task ReleaseAsync()
    {
        try
        {
            (await accepted.ConfigureAwait(false))?.Responses.Dispose();
        }
        catch (SocketException)
        {
            // 要求の呼び手へ伝わる受け入れの失敗
            // 解放する接続は無し
        }
    }

    /// <summary>接続した worker との通信路</summary>
    /// <param name="Stream">両方向の byte の流れ</param>
    /// <param name="Responses">
    /// 応答の読み取り口
    /// 解放すると通信路も閉じる読み取り口
    /// </param>
    private sealed record Connection(NetworkStream Stream, StreamReader Responses);
}
