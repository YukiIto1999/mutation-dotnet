using System.Text.Json;
using Mutation.Platform;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>Microsoft.Testing.Platform の server mode の testUpdates からのテスト実行状態の取り出しの検査</summary>
public sealed class PlatformNodesFacts
{
    /// <summary>action の node の状態と失敗の内容を観測順に取り出し、group・発見だけ・置き換えられた再試行を除くこと</summary>
    [Test]
    public async Task Action_states_are_taken_in_order_without_groups_discoveries_or_superseded_retries()
    {
        using var notification = JsonDocument.Parse(
            """
            {"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"00000000-0000-0000-0000-000000000000","changes":[
              {"node":{"uid":"g","display-name":"Group","node-type":"group","execution-state":"passed"}},
              {"node":{"uid":"a","display-name":"A","node-type":"action","execution-state":"in-progress"}},
              {"node":{"uid":"a","display-name":"A","node-type":"action","execution-state":"failed","error.message":"expected 5","error.stacktrace":"at A"}},
              {"node":{"uid":"b","display-name":"B","node-type":"action","execution-state":"discovered"}},
              {"node":{"uid":"c","display-name":"C","node-type":"action","execution-state":"failed","retry.is-superseded":true}},
              {"node":{"uid":"c","display-name":"C","node-type":"action","execution-state":"passed"}}
            ]}}
            """
        );

        var events = PlatformNodes.Events(notification.RootElement);

        await Assert
            .That(string.Join(',', events.Select(e => $"{e.Uid}:{e.DisplayName}:{e.State}")))
            .IsEqualTo("a:A:in-progress,a:A:failed,c:C:passed");
        await Assert.That(events[1].Detail).IsEqualTo("expected 5\nat A");
        await Assert.That(events[2].Detail).IsEmpty();
    }

    /// <summary>テスト単位の時間切れと例外は失敗、skip と取り消しは失敗でないこと</summary>
    [Test]
    [Arguments("failed", true)]
    [Arguments("timed-out", true)]
    [Arguments("error", true)]
    [Arguments("passed", false)]
    [Arguments("skipped", false)]
    [Arguments("canceled", false)]
    public async Task Timed_out_and_error_are_failures_but_skipped_and_canceled_are_not(
        string state,
        bool failure
    )
    {
        var update = new PlatformEvent("a", "A", state, "") { ErrorMessage = "boom" };

        await Assert.That(update.IsFailure).IsEqualTo(failure);
        await Assert.That(update.Failure is not null).IsEqualTo(failure);
    }

    /// <summary>失敗の通知から、種別と message と stack trace を失敗の記述に残し、時間切れは message がなくても時間切れと分かること</summary>
    [Test]
    public async Task Failure_text_keeps_kind_message_and_stack_and_names_a_timeout()
    {
        using var notification = JsonDocument.Parse(
            """
            {"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"r","changes":[
              {"node":{"uid":"a","display-name":"A","node-type":"action","execution-state":"error","error.message":"boom","error.stacktrace":"at A.Run()\n   at A.Main()"}},
              {"node":{"uid":"b","display-name":"B","node-type":"action","execution-state":"timed-out"}},
              {"node":{"uid":"c","display-name":"C","node-type":"action","execution-state":"passed","error.message":"ignored","error.stacktrace":"at C"}}
            ]}}
            """
        );

        var events = PlatformNodes.Events(notification.RootElement);

        await Assert.That(events[0].Failure).IsEqualTo("error: boom\nat A.Run()\nat A.Main()");
        await Assert.That(events[1].Failure).IsEqualTo("timed-out");
        await Assert.That(events[2].Failure).IsNull();
        await Assert.That(events[2].ErrorMessage).IsNull();
        await Assert.That(events[2].ErrorStackTrace).IsNull();
    }

    /// <summary>失敗の記述は例外の型を種別に続け、空の message を省き、stack trace は空行を除いた先頭の六行に留めること</summary>
    [Test]
    [Arguments(
        "System.InvalidOperationException",
        "boom",
        "failed: System.InvalidOperationException: boom"
    )]
    [Arguments("", "  ", "failed")]
    [Arguments(null, " boom ", "failed: boom")]
    public async Task Failure_text_names_the_exception_type_and_keeps_the_head_of_the_stack(
        string? exceptionType,
        string message,
        string head
    )
    {
        var stack = string.Join(
            "\n",
            Enumerable.Range(1, 8).Select(frame => $"  at Frame{frame}()\n")
        );

        var text = TestFailureText.Of("failed", exceptionType, message, stack);

        await Assert
            .That(text)
            .IsEqualTo(
                $"{head}\nat Frame1()\nat Frame2()\nat Frame3()\nat Frame4()\nat Frame5()\nat Frame6()"
            );
        await Assert
            .That(TestFailureText.Of("failed", exceptionType, message, " "))
            .IsEqualTo(head);
    }

    /// <summary>testUpdates 以外の通知と、変化の列を持たない testUpdates からは何も取り出さないこと</summary>
    [Test]
    [Arguments(
        """{"jsonrpc":"2.0","method":"client/log","params":{"level":"info","message":"x","changes":[{"node":{"uid":"a","execution-state":"passed"}}]}}"""
    )]
    [Arguments(
        """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"r","changes":null}}"""
    )]
    [Arguments(
        """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"r","changes":[{"other":{"uid":"a","execution-state":"passed"}}]}}"""
    )]
    [Arguments("""{"jsonrpc":"2.0","method":"testing/testUpdates/tests"}""")]
    [Arguments(
        """{"jsonrpc":"2.0","id":3,"result":{"changes":[{"node":{"uid":"a","execution-state":"passed"}}]}}"""
    )]
    public async Task Other_notifications_carry_no_states(string message)
    {
        using var notification = JsonDocument.Parse(message);

        await Assert.That(PlatformNodes.Events(notification.RootElement)).IsEmpty();
    }

    /// <summary>テスト通知は待っている要求の runId と変化の列を持つときだけ帰属し、テスト通知でない通知は妨げないこと</summary>
    [Test]
    [Arguments(
        """{"jsonrpc":"2.0","method":"client/log","params":{"level":"info","message":"x"}}""",
        true
    )]
    [Arguments(
        """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"run-1","changes":[]}}""",
        true
    )]
    [Arguments(
        """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"run-1","changes":null}}""",
        true
    )]
    [Arguments(
        """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"run-2","changes":[]}}""",
        false
    )]
    [Arguments(
        """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"run-1"}}""",
        false
    )]
    [Arguments(
        """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"run-1","changes":{}}}""",
        false
    )]
    [Arguments(
        """{"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"changes":[]}}""",
        false
    )]
    [Arguments("""{"jsonrpc":"2.0","method":"testing/testUpdates/tests"}""", false)]
    public async Task Test_updates_belong_to_the_awaited_run_only_by_its_run_id(
        string message,
        bool belongs
    )
    {
        using var notification = JsonDocument.Parse(message);

        await Assert
            .That(PlatformNodes.MatchesRequest(notification.RootElement, "run-1"))
            .IsEqualTo(belongs);
    }

    /// <summary>名簿を求める走査は発見だけの node と状態のない node も空の状態で残し、group と置き換えられた再試行は除くこと</summary>
    [Test]
    public async Task A_roster_sweep_keeps_discovered_and_stateless_tests_but_not_groups_or_superseded_retries()
    {
        using var notification = JsonDocument.Parse(
            """
            {"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"r","changes":[
              {"node":{"uid":"g","display-name":"Group","node-type":"group"}},
              {"node":{"uid":"a","display-name":"A","node-type":"action","execution-state":"discovered"}},
              {"node":{"uid":"b","display-name":"B","node-type":"action"}},
              {"node":{"uid":"c","display-name":"C","node-type":"action","execution-state":"failed","retry.is-superseded":true}},
              {"node":{"uid":"c","display-name":"C","node-type":"action","execution-state":"passed","retry.is-superseded":false}}
            ]}}
            """
        );

        var events = PlatformNodes
            .ReadEvents(notification.RootElement, includeRoster: true)
            .ToArray();

        await Assert
            .That(string.Join(',', events.Select(e => $"{e.Uid}:{e.State}")))
            .IsEqualTo("a:discovered,b:,c:passed");
    }

    /// <summary>所要時間は有限で負でない数値のときだけ取り、文字列や負の値は記録なしとすること</summary>
    [Test]
    [Arguments("12.5", 12.5)]
    [Arguments("0", 0d)]
    [Arguments("-1", null)]
    [Arguments("\"12\"", null)]
    [Arguments("null", null)]
    public async Task Durations_are_kept_only_when_they_are_non_negative_numbers(
        string recorded,
        double? expected
    )
    {
        using var notification = JsonDocument.Parse(
            $$$"""
            {"jsonrpc":"2.0","method":"testing/testUpdates/tests","params":{"runId":"r","changes":[
              {"node":{"uid":"a","display-name":"A","node-type":"action","execution-state":"passed","time.duration-ms":{{{recorded}}}}},
              {"node":{"uid":"b","display-name":"B","node-type":"action","execution-state":"passed"}}
            ]}}
            """
        );

        var events = PlatformNodes.Events(notification.RootElement);

        await Assert.That(events[0].DurationMs).IsEqualTo(expected);
        await Assert.That(events[1].DurationMs).IsNull();
    }
}
