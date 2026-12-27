using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>終わりの通知を受けずに途切れた検出行列の実行の行の検査</summary>
public sealed class MatrixReceiptGapFacts
{
    /// <summary>途中結果を受けていないテストを、通ったとも失敗したともせず未実行に残すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Tests_without_a_received_cell_stay_not_run_in_an_interrupted_row()
    {
        var id = Guid.NewGuid();
        var receipts = new MatrixReceipts(id, ["one", "two", "three"]);
        receipts.Receive(new WorkerResponse.MatrixBatch(id, ["one"], ["three"], true));

        var row = receipts.Row(
            [new(0), new(1), new(2)],
            new TestRoster(["one", "two", "three"], [0, 0, 0])
        );

        await Assert.That(row.NotRun).IsEquivalentTo([new TestIndex(1)]);
        await Assert.That(row.Failed).IsEquivalentTo([new TestIndex(2)]);
        await Assert.That(row.InterruptedRuns.Single().Passed).IsEquivalentTo([new TestIndex(0)]);
    }
}
