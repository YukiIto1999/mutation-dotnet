using System.Net.Sockets;
using Mutation.Infrastructure.Dotnet;
using Mutation.Infrastructure.Workers;

namespace Mutation.Tests;

/// <summary>worker との接続の置き場と、使わずに終えた接続の解放の検査</summary>
public sealed class WorkerChannelFacts
{
    /// <summary>要求を一つも送らずに破棄しても、接続した worker には接続の終わりが届き、置き場も残らないこと</summary>
    [Test]
    public async Task Disposing_an_unused_channel_ends_the_connection_of_the_worker()
    {
        var channel = new WorkerChannel();
        var address = channel.Address;
        using var worker = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await worker.ConnectAsync(new UnixDomainSocketEndPoint(address));
        await Assert.That(SpinWait.SpinUntil(() => channel.Connected, Patience.Limit)).IsTrue();

        channel.Dispose();

        var received = await worker.ReceiveAsync(new byte[1]).WaitAsync(Patience.Limit);
        await Assert.That(received).IsEqualTo(0);
        await Assert.That(Directory.Exists(Path.GetDirectoryName(address))).IsFalse();
    }

    /// <summary>接続を待つ要求は、口を閉じると応答なしで終わること</summary>
    [Test]
    public async Task Abandoning_the_channel_ends_a_request_that_waits_for_the_connection()
    {
        using var channel = new WorkerChannel();
        var exchange = channel.ExchangeAsync("{}");

        channel.Abandon();

        await Assert.That(await exchange.WaitAsync(Patience.Limit)).IsNull();
        await Assert.That(channel.Connected).IsFalse();
    }

    /// <summary>socket の directory は、存在して path が上限に収まる最初の置き場に、利用者だけが開ける権限で作られること</summary>
    [Test]
    public async Task The_socket_directory_goes_to_the_first_place_that_fits()
    {
        var root = Directory.CreateTempSubdirectory("mutation-tests-");
        try
        {
            var fits = root.CreateSubdirectory("a").FullName;
            var tooLong = root.CreateSubdirectory(new string('b', 60)).FullName;
            var missing = Path.Combine(root.FullName, "c");

            var created = SocketDirectory.Create("s", fits.Length + 20, [null, "relative", missing, tooLong, fits, root.FullName]);

            await Assert.That(Path.GetDirectoryName(created)).IsEqualTo(fits);
            if (!OperatingSystem.IsWindows())
            {
                await Assert.That(File.GetUnixFileMode(created)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            await Assert.That(() => SocketDirectory.Create("s", fits.Length, [tooLong, fits])).Throws<IOException>().WithMessageContaining(tooLong);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
