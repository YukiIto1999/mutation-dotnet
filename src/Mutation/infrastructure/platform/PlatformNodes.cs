using System.Text.Json;

namespace Mutation.Platform;

/// <summary>server mode の testUpdates が伝えたテスト一件の実行状態</summary>
/// <param name="Uid">テストの一意識別子</param>
/// <param name="DisplayName">テストの表示名</param>
/// <param name="State">
/// 実行状態
/// in-progress / passed / skipped / failed / timed-out / error / canceled
/// </param>
/// <param name="Detail">失敗の message と stack trace(なければ空)</param>
public sealed record PlatformEvent(string Uid, string DisplayName, string State, string Detail)
{
    /// <summary>runner が最終通知に記録したテスト一件の所要時間</summary>
    internal double? DurationMs { get; init; }

    /// <summary>runner が失敗に付けた message(失敗でなければ不在)</summary>
    internal string? ErrorMessage { get; init; }

    /// <summary>runner が失敗に付けた stack trace(失敗でなければ不在)</summary>
    internal string? ErrorStackTrace { get; init; }

    /// <summary>失敗の種別と message と stack trace の先頭の記述(失敗でなければ不在)</summary>
    public string? Failure =>
        IsFailure ? TestFailureText.Of(State, null, ErrorMessage, ErrorStackTrace) : null;

    /// <summary>
    /// テストの失敗を表す状態かの判定
    /// error はテスト内の例外
    /// timed-out はテスト単位の時間切れ
    /// </summary>
    public bool IsFailure => State is "failed" or "error" or "timed-out";
}

/// <summary>server mode の testUpdates 通知からの node の取り出し</summary>
public static class PlatformNodes
{
    /// <summary>実行要求に帰属するテスト通知の照合</summary>
    /// <param name="notification">受信した通知</param>
    /// <param name="runId">応答を待っている要求の実行 ID</param>
    /// <returns>テスト通知でない場合か同一要求のテスト通知である場合に真</returns>
    internal static bool MatchesRequest(JsonElement notification, string runId) =>
        Text(notification, "method") != "testing/testUpdates/tests"
        || (
            notification.TryGetProperty("params", out var parameters)
            && Text(parameters, "runId") == runId
            && parameters.TryGetProperty("changes", out var changes)
            && changes.ValueKind is JsonValueKind.Array or JsonValueKind.Null
        );

    /// <summary>testUpdates 通知一件の node の列(他の通知なら空)</summary>
    /// <param name="notification">通知の message 全体</param>
    /// <returns>変化を伝えた node</returns>
    public static IEnumerable<JsonElement> Of(JsonElement notification)
    {
        if (
            !notification.TryGetProperty("method", out var method)
            || method.GetString() != "testing/testUpdates/tests"
            || !notification.TryGetProperty("params", out var parameters)
            || !parameters.TryGetProperty("changes", out var changes)
            || changes.ValueKind != JsonValueKind.Array
        )
        {
            yield break;
        }

        foreach (var change in changes.EnumerateArray())
        {
            if (change.TryGetProperty("node", out var node))
            {
                yield return node;
            }
        }
    }

    /// <summary>testUpdates 通知一件からのテストの実行状態の取り出し</summary>
    /// <remarks>group の node と発見だけの状態と後の再試行に置き換えられた結果の除外</remarks>
    /// <param name="notification">通知の message 全体</param>
    /// <returns>テストの実行状態の観測順の列</returns>
    public static IReadOnlyList<PlatformEvent> Events(JsonElement notification) =>
        ReadEvents(notification, false).ToArray();

    /// <summary>受信フレームの寿命内で読むテストの状態通知</summary>
    /// <param name="notification">現在の通知</param>
    /// <param name="includeRoster">結果に至らない追加テストの識別も必要な全件走査の指定</param>
    /// <returns>再試行で取り消されていないテストの状態</returns>
    internal static IEnumerable<PlatformEvent> ReadEvents(
        JsonElement notification,
        bool includeRoster
    )
    {
        foreach (var node in Of(notification))
        {
            var state = Text(node, "execution-state");
            if (
                Text(node, "node-type") == "group"
                || (!includeRoster && state is null or "discovered")
                || PlatformChannel.IsTrue(node, "retry.is-superseded")
            )
            {
                continue;
            }

            yield return Event(node, state ?? "");
        }
    }

    /// <summary>
    /// テスト一件の node からの実行状態
    /// 失敗なら message と stack trace を添付
    /// </summary>
    private static PlatformEvent Event(JsonElement node, string state)
    {
        var failed = state is "failed" or "error" or "timed-out";
        var message = failed ? Text(node, "error.message") : null;
        var stackTrace = failed ? Text(node, "error.stacktrace") : null;
        return new PlatformEvent(
            Text(node, "uid") ?? "",
            Text(node, "display-name") ?? "",
            state,
            failed ? string.Concat(message, "\n", stackTrace) : ""
        )
        {
            ErrorMessage = message,
            ErrorStackTrace = stackTrace,
            DurationMs =
                node.TryGetProperty("time.duration-ms", out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var ms)
                && double.IsFinite(ms)
                && ms >= 0
                    ? ms
                    : null,
        };
    }

    /// <summary>node の文字列 property(なければ不在)</summary>
    private static string? Text(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
