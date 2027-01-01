using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutation.Platform;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>server mode のテスト実行体との Content-Length 枠付き JSON-RPC の接続の検査</summary>
public sealed class PlatformChannelFacts
{
    /// <summary>初期化は自分の id の応答だけを受け実行体からの要求には同じ id で未対応と答え他の id や文字列の id の応答を読み飛ばすこと</summary>
    [Test]
    public async Task Initialize_answers_host_requests_and_skips_foreign_replies_until_its_own()
    {
        using var host = new PlatformHostDouble();
        host.Send(
            """{"jsonrpc":"2.0","id":"host-7","method":"client/attachDebugger","params":{}}"""
        );
        host.Send(
            """{"jsonrpc":"2.0","method":"client/log","params":{"level":"info","message":"starting"}}"""
        );
        host.Send(
            """{"jsonrpc":"2.0","id":2,"result":{"capabilities":{"testing":{"supportsDiscovery":false}}}}"""
        );
        host.Send(
            """{"jsonrpc":"2.0","id":"1","result":{"capabilities":{"testing":{"supportsDiscovery":false}}}}"""
        );
        host.Send(
            """{"jsonrpc":"2.0","id":1,"result":{"capabilities":{"testing":{"supportsDiscovery":true,"multipleConnectionProvider":false}}}}"""
        );

        var testing = host.Channel.Initialize();

        await Assert.That(PlatformChannel.IsTrue(testing, "supportsDiscovery")).IsTrue();
        using var request = host.Receive();
        await Assert
            .That(request.RootElement.GetProperty("method").GetString())
            .IsEqualTo("initialize");
        await Assert.That(request.RootElement.GetProperty("id").GetInt32()).IsEqualTo(1);
        await Assert.That(request.RootElement.GetProperty("jsonrpc").GetString()).IsEqualTo("2.0");
        using var declined = host.Receive();
        await Assert.That(declined.RootElement.GetProperty("id").GetString()).IsEqualTo("host-7");
        await Assert
            .That(declined.RootElement.GetProperty("error").GetProperty("code").GetInt32())
            .IsEqualTo(-32601);
    }

    /// <summary>初期化の失敗応答・testing の能力のない応答・受け身の controller の接続はテストを走らせられない接続として失敗すること</summary>
    [Test]
    [Arguments("""{"jsonrpc":"2.0","id":1,"error":{"code":-32603,"message":"boom"}}""")]
    [Arguments("""{"jsonrpc":"2.0","id":1}""")]
    [Arguments("""{"jsonrpc":"2.0","id":1,"result":{}}""")]
    [Arguments("""{"jsonrpc":"2.0","id":1,"result":{"capabilities":{}}}""")]
    [Arguments(
        """{"jsonrpc":"2.0","id":1,"result":{"capabilities":{"testing":{"multipleConnectionProvider":true}}}}"""
    )]
    public async Task Initialize_fails_without_a_usable_testing_capability(string reply)
    {
        using var host = new PlatformHostDouble();
        host.Send(reply);

        await Assert
            .That(Capture(() => host.Channel.Initialize()) is InvalidOperationException)
            .IsTrue();
    }

    /// <summary>要求は順に増える id で送り待つ id の応答までの通知を順に渡し古い要求の応答を読み飛ばすこと</summary>
    [Test]
    public async Task Await_hands_over_notifications_in_order_and_returns_the_reply_of_the_awaited_request()
    {
        using var host = new PlatformHostDouble();
        var first = host.Channel.Request(
            "testing/discoverTests",
            new JsonObject { ["runId"] = "a" }
        );
        var second = host.Channel.Request("testing/runTests", new JsonObject { ["runId"] = "b" });
        host.Send(
            """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"b","changes":[]}}"""
        );
        host.Send("""{"jsonrpc":"2.0","id":1,"result":{"from":"first"}}""");
        host.Send("""{"jsonrpc":"2.0","method":"client/log","params":{"message":"x"}}""");
        host.Send("""{"jsonrpc":"2.0","id":2,"result":{"from":"second"}}""");
        var methods = new List<string>();

        var reply = host.Channel.Await(
            second,
            notification => methods.Add(notification.GetProperty("method").GetString()!)
        );

        await Assert.That(second).IsEqualTo(first + 1);
        await Assert.That(reply.Error).IsNull();
        await Assert.That(reply.Result?.GetProperty("from").GetString()).IsEqualTo("second");
        await Assert
            .That(string.Join(',', methods))
            .IsEqualTo("testing/testUpdates/tests,client/log");
        using var sent = host.Receive();
        await Assert.That(sent.RootElement.GetProperty("id").GetInt32()).IsEqualTo(first);
        await Assert
            .That(sent.RootElement.GetProperty("params").GetProperty("runId").GetString())
            .IsEqualTo("a");
    }

    /// <summary>error の応答は result を持たない失敗として返し result のない成功は両方を不在で返すこと</summary>
    [Test]
    public async Task Error_replies_and_empty_successes_are_told_apart()
    {
        using var host = new PlatformHostDouble();
        var failing = host.Channel.Request("testing/runTests", new JsonObject());
        var empty = host.Channel.Request("testing/runTests", new JsonObject());
        host.Send("""{"jsonrpc":"2.0","id":1,"error":{"code":-32000,"message":"no tests"}}""");
        host.Send("""{"jsonrpc":"2.0","id":2}""");

        var failed = host.Channel.Await(failing, _ => { });
        var succeeded = host.Channel.Await(empty, _ => { });

        await Assert.That(failed.Result).IsNull();
        await Assert.That(failed.Error).Contains("no tests");
        await Assert.That(succeeded.Result).IsNull();
        await Assert.That(succeeded.Error).IsNull();
    }

    /// <summary>params のない通知は params を持たず params のある通知はそれを運ぶこと</summary>
    [Test]
    public async Task Notifications_carry_params_only_when_given()
    {
        using var host = new PlatformHostDouble();

        host.Channel.Notify("exit", null);
        host.Channel.Notify("$/cancelRequest", new JsonObject { ["id"] = 4 });

        using var exit = host.Receive();
        using var cancel = host.Receive();
        await Assert.That(exit.RootElement.GetProperty("method").GetString()).IsEqualTo("exit");
        await Assert.That(exit.RootElement.TryGetProperty("params", out _)).IsFalse();
        await Assert
            .That(cancel.RootElement.GetProperty("params").GetProperty("id").GetInt32())
            .IsEqualTo(4);
    }

    /// <summary>
    /// header の他の行や小文字の Content-Length を受け入れること
    /// header が閉じる前に切れた接続と Content-Length のない header を失敗にすること
    /// </summary>
    [Test]
    [Arguments(
        "Content-Type: application/jsonrpc; charset=utf-8\r\ncontent-length: 24\r\n\r\n{\"jsonrpc\":\"2.0\",\"id\":1}",
        false
    )]
    [Arguments("Content-Type: application/jsonrpc\r\n\r\n{}", true)]
    [Arguments("Content-Len", true)]
    public async Task Frames_are_read_by_their_content_length_header(string frame, bool fails)
    {
        using var host = new PlatformHostDouble();
        host.WriteRaw(frame);
        host.CloseSending();

        var outcome = Capture(() => host.Channel.Await(1, _ => { }));

        await Assert.That(outcome is InvalidOperationException).IsEqualTo(fails);
    }

    /// <summary>
    /// 実行体が終わっても届いていた応答は読むこと
    /// 応答が届いていなければ実行体が終わった様子を添えて待つのをやめること
    /// </summary>
    [Test]
    public async Task A_reply_sent_before_the_host_ended_is_read_and_a_missing_one_stops_the_wait()
    {
        using var host = new PlatformHostDouble();
        host.Send("""{"jsonrpc":"2.0","id":1,"result":{"ok":true}}""");
        host.End("exit code 3");

        var reply = host.Channel.Await(1, _ => { });
        var missing = Capture(() => host.Channel.Await(2, _ => { }));

        await Assert
            .That(reply.Result is { } result && PlatformChannel.IsTrue(result, "ok"))
            .IsTrue();
        await Assert.That(missing?.Message).Contains("exit code 3");
    }

    /// <summary>実行体が接続する前に終わればその様子を添えて受理をやめること</summary>
    [Test]
    public async Task Accept_stops_when_the_host_ends_before_connecting()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var outcome = Capture(() => PlatformChannel.Accept(listener, () => "exit code 134"));

            await Assert.That(outcome is InvalidOperationException).IsTrue();
            await Assert.That(outcome?.Message).Contains("exit code 134");
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>操作の例外の捕捉(投げなければ不在)</summary>
    private static Exception? Capture(Func<object> action)
    {
        try
        {
            (action() as IDisposable)?.Dispose();
            return null;
        }
        catch (Exception exception)
            when (exception is InvalidOperationException or IOException or JsonException)
        {
            return exception;
        }
    }
}
