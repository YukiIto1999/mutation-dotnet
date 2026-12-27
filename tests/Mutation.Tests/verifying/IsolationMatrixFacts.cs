using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>strict の検出行列で、新規 process の途中結果と最終応答を突き合わせた判定と行の検査</summary>
public sealed class IsolationMatrixFacts
{
    /// <summary>名簿の先頭のテスト名</summary>
    private const string AddTest = "Calc.Add";

    /// <summary>名簿の二番目のテスト名</summary>
    private const string SubTest = "Calc.Sub";

    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    private const double BudgetMs = 30_000;

    /// <summary>二件のテストの名簿</summary>
    private static readonly TestRoster Roster = new([AddTest, SubTest], [10, 10]);

    /// <summary>全件を隔離して実行する変異の計画</summary>
    private static readonly MutantPlan Plan = new(
        new MutantId(1),
        new MutantExecution.Isolated([new(0), new(1)], BudgetMs)
    );

    /// <summary>先頭が成功し二番目が失敗した途中結果。RunId は worker が要求の識別子へ置き換える</summary>
    private static readonly WorkerResponse.MatrixBatch[] Cells =
    [
        new(Guid.Empty, [AddTest], [], true),
        new(Guid.Empty, [], [SubTest], true),
    ];

    /// <summary>二番目のテストだけが失敗した最終応答</summary>
    private static readonly WorkerResponse.RunCompleted SubFails = new(
        WorkerContract.OutcomeKilled,
        SubTest,
        2,
        1,
        true,
        [SubTest],
        [AddTest, SubTest]
    );

    /// <summary>途中結果と最終応答がそろって一致したときだけ、検出を確定し行を完成とする</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task Agreeing_cells_and_final_settle_the_detection_and_complete_the_row()
    {
        using var run = ScriptedWorkerRun.WithMatrixBatches(
            Batches(Cells),
            NoCrash(),
            ScriptedWorkerRun.IsolatedAnswer(1, SubFails)
        );

        var outcome = await run.IsolateMatrixAsync(Roster, Plan);

        await Assert.That(outcome.Verdict).IsEqualTo(new MutantVerdict.Killed(SubTest));
        await Assert.That(outcome.Detection!.IsComplete).IsTrue();
        await Assert.That(outcome.Detection.Failed.Single()).IsEqualTo(new TestIndex(1));
        await Assert.That(outcome.Detection.InterruptedRuns).IsEmpty();
    }

    /// <summary>途中結果に欠陥があるか、最終応答が途中結果と食い違えば、どちらの判定も採らず runner の失敗にする</summary>
    /// <param name="kind">途中結果か最終応答の食い違いの種類</param>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    [Arguments("final-blames-another-test")]
    [Arguments("final-of-another-run")]
    [Arguments("cell-of-another-run")]
    [Arguments("duplicate-cell")]
    public async Task Cells_and_a_final_that_disagree_leave_the_mutant_unjudged(string kind)
    {
        var final = kind switch
        {
            "final-blames-another-test" => SubFails with
            {
                KillerTest = AddTest,
                FailedTestIds = [AddTest],
            },
            "final-of-another-run" => SubFails with { MatrixRunId = Guid.NewGuid() },
            _ => SubFails,
        };
        WorkerResponse.MatrixBatch[] cells = kind switch
        {
            "cell-of-another-run" => [Cells[0] with { RunId = Guid.NewGuid() }, Cells[1]],
            "duplicate-cell" => [.. Cells, Cells[1]],
            _ => Cells,
        };
        using var run = ScriptedWorkerRun.WithMatrixBatches(
            Batches(cells),
            NoCrash(),
            ScriptedWorkerRun.IsolatedAnswer(1, final)
        );

        var outcome = await run.IsolateMatrixAsync(Roster, Plan);

        await Assert
            .That(outcome.Verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })
            .IsTrue();
        await Assert.That(outcome.Detection!.IsComplete).IsFalse();
        await Assert.That(outcome.Detection.Failed).IsEmpty();
    }

    /// <summary>最終応答の前に worker が落ちたら、未判定のまま受け取った途中結果を中断した実行として行に残す</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_that_dies_after_cells_keeps_them_as_an_interrupted_run()
    {
        var crash = new Dictionary<string, string[]> { [ScriptedWorkerRun.IsolatedKey(1)] = [] };
        using var run = ScriptedWorkerRun.WithMatrixBatches(
            Batches(Cells),
            crash,
            ScriptedWorkerRun.IsolatedAnswer(1, SubFails)
        );

        var outcome = await run.IsolateMatrixAsync(Roster, Plan);

        await Assert.That(outcome.Verdict is MutantVerdict.Unjudged).IsTrue();
        await Assert.That(outcome.WorkerCrashed).IsTrue();
        await Assert.That(outcome.ExecutedTests).IsEqualTo(2);
        var row = outcome.Detection!;
        await Assert.That(row.IsComplete).IsFalse();
        var interrupted = row.InterruptedRuns.Single();
        await Assert.That(interrupted.Passed.Single()).IsEqualTo(new TestIndex(0));
        await Assert.That(interrupted.Failed.Single()).IsEqualTo(new TestIndex(1));
    }

    /// <summary>変異の隔離実行のキーに対する途中結果の台本</summary>
    private static Dictionary<string, WorkerResponse.MatrixBatch[]> Batches(
        WorkerResponse.MatrixBatch[] cells
    ) => new() { [ScriptedWorkerRun.IsolatedKey(1)] = cells };

    /// <summary>process を終えない台本</summary>
    private static Dictionary<string, string[]> NoCrash() => [];
}
