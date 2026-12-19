extern alias mutationWorker;

using System.Text.Json;
using mutationWorker::Mutation.Platform;
using mutationWorker::Mutation.Worker;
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

        await Assert.That(string.Join(',', events.Select(e => $"{e.Uid}:{e.State}"))).IsEqualTo("a:in-progress,a:failed,c:passed");
        await Assert.That(events[1].Detail).IsEqualTo("expected 5\nat A");
        await Assert.That(events[1].IsFailure).IsTrue();
    }

    /// <summary>テスト単位の時間切れと例外は失敗、skip と取り消しは失敗でないこと</summary>
    [Test]
    public async Task Timed_out_and_error_are_failures_but_skipped_and_canceled_are_not()
    {
        await Assert.That(new PlatformEvent("a", "A", "timed-out", "").IsFailure).IsTrue();
        await Assert.That(new PlatformEvent("a", "A", "error", "").IsFailure).IsTrue();
        await Assert.That(new PlatformEvent("a", "A", "skipped", "").IsFailure).IsFalse();
        await Assert.That(new PlatformEvent("a", "A", "canceled", "").IsFailure).IsFalse();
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
              {"node":{"uid":"c","display-name":"C","node-type":"action","execution-state":"passed"}}
            ]}}
            """
        );

        var events = PlatformNodes.Events(notification.RootElement);

        await Assert.That(events[0].Failure).IsEqualTo("error: boom\nat A.Run()\nat A.Main()");
        await Assert.That(events[1].Failure).IsEqualTo("timed-out");
        await Assert.That(events[2].Failure).IsNull();
    }

    /// <summary>testUpdates 以外の通知からは何も取り出さないこと</summary>
    [Test]
    public async Task Other_notifications_carry_no_states()
    {
        using var notification = JsonDocument.Parse("""{"jsonrpc":"2.0","method":"client/log","params":{"level":"info","message":"x"}}""");

        await Assert.That(PlatformNodes.Events(notification.RootElement)).IsEmpty();
    }

    /// <summary>同名のデータ行を表示名ではなく UID で照合する全件走査</summary>
    [Test]
    public async Task Unfiltered_results_keep_the_actual_distinct_uids_and_final_states()
    {
        var run = new PlatformRun([
            new("row-2", "same name", "in-progress", ""),
            new("row-2", "same name", "failed", "assertion"),
            new("row-1", "same name", "passed", ""),
        ], [], false);
        var results = PlatformRoster.Results(["row-1", "row-2"], run);
        await Assert.That(results["row-1"].State).IsEqualTo("passed");
        await Assert.That(results["row-2"].Detail).IsEqualTo("assertion");
    }

    /// <summary>既知の検出があっても全件の帰属を証明できない走査の拒否</summary>
    [Test]
    [Arguments("extra", "discovered")]
    [Arguments("extra", "passed")]
    [Arguments("known", "failed")]
    [Arguments("other", "in-progress")]
    [Arguments("other", "skipped")]
    [Arguments("other", "canceled")]
    public async Task A_known_failure_cannot_mask_an_invalid_or_incomplete_roster(string uid, string state)
    {
        var run = new PlatformRun([
            new("known", "one", "failed", "witness"),
            new(uid, "two", state, ""),
        ], [], false);
        var error = Assert.Throws<InvalidOperationException>(() => PlatformRoster.Results(["known", "other"], run));
        await Assert.That(error.Message).Contains(uid);
    }

    /// <summary>全テストが完了していても基盤の異常を検出にしないこと</summary>
    [Test]
    public async Task Platform_fault_after_the_last_case_invalidates_the_entire_sweep()
    {
        var run = new PlatformRun([new("case", "test", "failed", "")], ["server disconnected"], false);
        var error = Assert.Throws<InvalidOperationException>(() => PlatformRoster.Results(["case"], run));
        await Assert.That(error.Message).Contains("server disconnected");
    }
}
