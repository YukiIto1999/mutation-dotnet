using System.Net.Sockets;
using System.Text;
using Mutation.Infrastructure.Dotnet;
using Mutation.Infrastructure.Workers;

namespace Mutation.Tests;

/// <summary>worker との接続の置き場と使わずに終えた接続の解放の検査</summary>
public sealed class WorkerChannelFacts
{
    /// <summary>要求を一つも送らずに破棄しても接続した worker には接続の終わりが届き置き場も残らないこと</summary>
    [Test]
    public async Task Disposing_an_unused_channel_ends_the_connection_of_the_worker()
    {
        var channel = new WorkerChannel();
        var address = channel.Address;
        using var worker = new Socket(
            AddressFamily.Unix,
            SocketType.Stream,
            ProtocolType.Unspecified
        );
        await worker.ConnectAsync(new UnixDomainSocketEndPoint(address));
        await Assert.That(SpinWait.SpinUntil(() => channel.Connected, Patience.Limit)).IsTrue();

        channel.Dispose();

        var received = await worker.ReceiveAsync(new byte[1]).WaitAsync(Patience.Limit);
        await Assert.That(received).IsEqualTo(0);
        await Assert.That(Directory.Exists(Path.GetDirectoryName(address))).IsFalse();
    }

    /// <summary>置き場は worker が接続した時点で消え CLI が破棄の前に強制終了されても残らないこと</summary>
    [Test]
    public async Task The_place_disappears_as_soon_as_the_worker_connects()
    {
        using var channel = new WorkerChannel();
        using var worker = new Socket(
            AddressFamily.Unix,
            SocketType.Stream,
            ProtocolType.Unspecified
        );
        await worker.ConnectAsync(new UnixDomainSocketEndPoint(channel.Address));

        await Assert
            .That(
                SpinWait.SpinUntil(
                    () => !Directory.Exists(Path.GetDirectoryName(channel.Address)),
                    Patience.Limit
                )
            )
            .IsTrue();
    }

    /// <summary>worker が接続しないまま破棄すると接続を待つ要求が応答なしで終わり置き場も残らないこと</summary>
    [Test]
    public async Task Disposing_a_channel_without_a_connection_ends_the_waiting_request()
    {
        var channel = new WorkerChannel();
        var exchange = channel.ExchangeAsync("{}");

        channel.Dispose();

        await Assert.That(await exchange.WaitAsync(Patience.Limit)).IsNull();
        await Assert.That(Directory.Exists(Path.GetDirectoryName(channel.Address))).IsFalse();
    }

    /// <summary>接続を待つ要求は口を閉じると応答なしで終わること</summary>
    [Test]
    public async Task Abandoning_the_channel_ends_a_request_that_waits_for_the_connection()
    {
        using var channel = new WorkerChannel();
        var exchange = channel.ExchangeAsync("{}");

        channel.Abandon();

        await Assert.That(await exchange.WaitAsync(Patience.Limit)).IsNull();
        await Assert.That(channel.Connected).IsFalse();
    }

    /// <summary>socket の directory は既存の置き場のうち path が上限に収まり作成を断られない最初の置き場に利用者だけが開ける権限で作られること</summary>
    [Test]
    public async Task The_socket_directory_goes_to_the_first_place_that_fits()
    {
        var root = Directory.CreateTempSubdirectory("mutation-tests-");
        try
        {
            var fits = root.CreateSubdirectory("a").FullName;
            var tooLong = root.CreateSubdirectory(new string('b', 60)).FullName;
            var missing = Path.Combine(root.FullName, "c");
            var refused = root.CreateSubdirectory("d").FullName;
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(refused, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
            var limit = Encoding.UTF8.GetByteCount(Path.Combine(fits, "s-0123456789ABCDEF"));

            var created = SocketDirectory.Create(
                "s",
                limit,
                [null, "relative", missing, tooLong, .. Refusing(refused), fits, root.FullName]
            );

            await Assert.That(Path.GetDirectoryName(created)).IsEqualTo(fits);
            if (!OperatingSystem.IsWindows())
            {
                await Assert
                    .That(File.GetUnixFileMode(created))
                    .IsEqualTo(
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    );
            }
            await Assert
                .That(() => SocketDirectory.Create("s", limit - 1, [tooLong, fits]))
                .Throws<IOException>()
                .WithMessageContaining($"({limit - 1} byte)")
                .And.WithMessageContaining($"{tooLong}, {fits}");
            foreach (var place in Refusing(refused))
            {
                var error = await Assert
                    .That(() => SocketDirectory.Create("s", limit, [place]))
                    .Throws<IOException>();
                await Assert.That(error?.InnerException).IsNotNull();
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 書き込めない directory
    /// 権限で作成を断れない機と利用者では候補外
    /// </summary>
    private static string[] Refusing(string directory) =>
        OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess ? [] : [directory];
}
