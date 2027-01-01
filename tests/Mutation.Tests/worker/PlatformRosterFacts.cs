extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>要求した名簿に Microsoft.Testing.Platform の server mode で受けたテスト状態を照合する検査</summary>
public sealed class PlatformRosterFacts
{
    /// <summary>同名のデータ行を表示名ではなく UID で照合する全件走査</summary>
    [Test]
    public async Task Unfiltered_results_keep_the_actual_distinct_uids_and_final_states()
    {
        var run = new PlatformRun(
            [
                new("row-2", "same name", "in-progress", ""),
                new("row-2", "same name", "failed", "assertion"),
                new("row-1", "same name", "passed", ""),
            ],
            [],
            false
        );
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
    public async Task A_known_failure_cannot_mask_an_invalid_or_incomplete_roster(
        string uid,
        string state
    )
    {
        var run = new PlatformRun(
            [new("known", "one", "failed", "witness"), new(uid, "two", state, "")],
            [],
            false
        );
        var error = Assert.Throws<InvalidOperationException>(() =>
            PlatformRoster.Results(["known", "other"], run)
        );
        await Assert.That(error.Message).Contains(uid);
    }

    /// <summary>全テストが完了していても基盤の異常を検出にしないこと</summary>
    [Test]
    public async Task Platform_fault_after_the_last_case_invalidates_the_entire_sweep()
    {
        var run = new PlatformRun(
            [new("case", "test", "failed", "")],
            ["server disconnected"],
            false
        );
        var error = Assert.Throws<InvalidOperationException>(() =>
            PlatformRoster.Results(["case"], run)
        );
        await Assert.That(error.Message).Contains("server disconnected");
    }
}
