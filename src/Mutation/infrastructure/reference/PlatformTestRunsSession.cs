using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutation.Platform;

namespace Mutation.Infrastructure.Reference;

internal static partial class PlatformTestRuns
{
    /// <summary>実行体の接続を受けた後に選択済みのテストを一回実行させてから exit を通知する処理</summary>
    /// <param name="listener">実行体に --client-port で教えた待ち受け</param>
    /// <param name="uids">実行するテストの UID(空なら全件)</param>
    /// <param name="gone">実行体が終わっていればその様子を返し動いていれば不在を返す問い合わせ</param>
    /// <returns>
    /// 受けた状態
    /// 結果の外の異常
    /// </returns>
    private static (IReadOnlyList<PlatformEvent> Events, string? Fault) Session(
        TcpListener listener,
        IReadOnlyList<string> uids,
        Func<string?> gone
    )
    {
        var events = new List<PlatformEvent>();
        string? fault = null;
        try
        {
            using var channel = PlatformChannel.Accept(listener, gone);
            channel.Initialize();
            var runId = Guid.NewGuid().ToString();
            var parameters = new JsonObject { ["runId"] = runId };
            if (uids.Count > 0)
            {
                // 実行体が UID でテストを選択(表示名は照合に不使用)
                parameters["tests"] = new JsonArray([
                    .. uids.Select(uid =>
                        (JsonNode)new JsonObject { ["uid"] = uid, ["display-name"] = uid }
                    ),
                ]);
            }

            var id = channel.Request("testing/runTests", parameters);
            var reply = channel.Await(
                id,
                notification =>
                {
                    if (PlatformNodes.MatchesRequest(notification, runId))
                    {
                        events.AddRange(
                            PlatformNodes.ReadEvents(notification, includeRoster: false)
                        );
                    }
                    else
                    {
                        fault ??= "実行中の要求に属さないテストの通知を受けた";
                    }
                }
            );
            if (reply.Error is { } error)
            {
                fault ??= $"server mode でのテストの実行の要求が失敗した: {error}";
            }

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
            fault ??= exception.Message;
        }

        return (events, fault);
    }
}
