using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>最終応答と区別する一回の全件実行の途中証拠の検査</summary>
public sealed class MatrixReceiptFacts
{
    /// <summary>全 UID の途中結果があっても実行完了ではないこと</summary>
    [Test]
    public async Task Receiving_every_cell_without_a_final_is_not_a_complete_matrix()
    {
        var id = Guid.NewGuid();
        var receipts = new MatrixReceipts(id, ["one", "two"]);
        receipts.Receive(new WorkerResponse.MatrixBatch(id, ["one"], ["two"], true));
        var row = receipts.Row([new(0), new(1)], new TestRoster(["one", "two"], [0, 0]));
        await Assert.That(row.NotRun.Count).IsEqualTo(0);
        await Assert.That(row.IsComplete).IsFalse();
        await Assert.That(row.InterruptedRuns.Single().Failed.Single()).IsEqualTo(new TestIndex(1));
        var final = new WorkerResponse.RunCompleted(
            WorkerContract.OutcomeKilled,
            "one",
            2,
            0,
            true,
            ["one"],
            ["one", "two"]
        )
        {
            MatrixRunId = id,
        };
        await Assert.That(receipts.Agrees(final)).IsFalse();
        await Assert.That(receipts.Agrees(final with { FailedTestIds = ["two"] })).IsTrue();
        await Assert
            .That(
                receipts.Agrees(
                    final with
                    {
                        FailedTestIds = ["two"],
                        MatrixRunId = Guid.NewGuid(),
                    }
                )
            )
            .IsFalse();
    }

    /// <summary>変異に触れる前と触れた後の成功だけの通知は受け取り、触れた後に触れていないと伝える通知は矛盾とすること</summary>
    [Test]
    public async Task Reach_never_goes_back_between_batches_of_passing_tests()
    {
        var id = Guid.NewGuid();
        var receipts = new MatrixReceipts(id, ["one", "two", "three"]);
        receipts.Receive(new WorkerResponse.MatrixBatch(id, ["one"], [], false));
        receipts.Receive(new WorkerResponse.MatrixBatch(id, ["two"], [], true));
        await Assert.That(receipts.Defect).IsNull();
        receipts.Receive(new WorkerResponse.MatrixBatch(id, ["three"], [], false));
        await Assert.That(receipts.Defect).IsNotNull();
    }

    /// <summary>後続の矛盾による先行セルの失効</summary>
    /// <param name="kind">先行する成功通知と両立しない後続通知の種類</param>
    [Test]
    [Arguments("run")]
    [Arguments("duplicate")]
    [Arguments("unexpected")]
    [Arguments("roster-fault")]
    [Arguments("unreached-failure")]
    public async Task A_defective_frame_revokes_the_execution(string kind)
    {
        var id = Guid.NewGuid();
        var receipts = new MatrixReceipts(id, ["one", "two"]);
        receipts.Receive(new WorkerResponse.MatrixBatch(id, ["one"], [], false));
        await Assert.That(receipts.Defect).IsNull();
        var batch = new WorkerResponse.MatrixBatch(id, [], ["two"], true);
        receipts.Receive(
            kind switch
            {
                "run" => batch with { RunId = Guid.NewGuid() },
                "duplicate" => batch with { FailedIds = ["one"] },
                "unexpected" => batch with { FailedIds = ["other"] },
                "roster-fault" => batch with { Fault = "mismatched roster" },
                _ => batch with { Reached = false },
            }
        );
        receipts.Receive(batch);
        await Assert.That(receipts.Defect).IsNotNull();
    }
}
