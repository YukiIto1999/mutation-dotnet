using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>検出行列の途中結果を受理する条件と、最終応答との照合の検査</summary>
public sealed class MatrixReceiptRefusalFacts
{
    /// <summary>別の実行の通知、実行の ID を持たない要求、UID の重なる要求では、最初の通知から欠陥とすること</summary>
    /// <param name="kind">受理できない要求か通知の種類</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("other-run")]
    [Arguments("empty-run")]
    [Arguments("duplicate-request")]
    public async Task An_ambiguous_request_or_a_foreign_batch_is_a_defect_from_the_first_frame(
        string kind
    )
    {
        var id = kind == "empty-run" ? Guid.Empty : Guid.NewGuid();
        string[] requested = kind == "duplicate-request" ? ["one", "one", "two"] : ["one", "two"];
        var receipts = new MatrixReceipts(id, requested);

        receipts.Receive(
            new WorkerResponse.MatrixBatch(
                kind == "other-run" ? Guid.NewGuid() : id,
                ["one"],
                ["two"],
                true
            )
        );

        await Assert.That(receipts.Defect).IsNotNull();
        await Assert.That(receipts.Count).IsEqualTo(0);
    }

    /// <summary>失敗だけの通知は受理し、成功も失敗も持たない通知は欠陥とすること</summary>
    /// <param name="failure">成功を持たない通知の、失敗の UID。空なら失敗も持たない</param>
    /// <param name="accepted">受理するか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("two", true)]
    [Arguments("", false)]
    public async Task A_batch_needs_at_least_one_terminal_cell(string failure, bool accepted)
    {
        var id = Guid.NewGuid();
        var receipts = new MatrixReceipts(id, ["one", "two"]);
        string[] failed = failure.Length == 0 ? [] : [failure];

        receipts.Receive(new WorkerResponse.MatrixBatch(id, [], failed, true));

        await Assert.That(receipts.Defect is null).IsEqualTo(accepted);
        await Assert.That(receipts.Count).IsEqualTo(failed.Length);
    }

    /// <summary>受けた成功のセルを最終応答が失敗と伝えれば、他のセルが合っていても一致としないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_final_that_fails_a_received_passing_cell_disagrees()
    {
        var id = Guid.NewGuid();
        var receipts = new MatrixReceipts(id, ["one", "two"]);
        receipts.Receive(new WorkerResponse.MatrixBatch(id, ["one"], ["two"], true));
        var final = new WorkerResponse.RunCompleted(
            WorkerContract.OutcomeKilled,
            "one",
            2,
            0,
            true,
            ["one", "two"],
            ["one", "two"]
        )
        {
            MatrixRunId = id,
        };

        await Assert.That(receipts.Agrees(final)).IsFalse();
    }
}
