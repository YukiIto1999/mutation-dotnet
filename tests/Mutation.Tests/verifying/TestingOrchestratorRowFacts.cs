using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>隔離 process の実行が 検出行列の行を残す条件の検査</summary>
public sealed class TestingOrchestratorRowFacts
{
    /// <summary>名簿の先頭のテスト名</summary>
    private const string AddTest = "Calc.Add";

    /// <summary>名簿の二番目のテスト名</summary>
    private const string SubTest = "Calc.Sub";

    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    private const double BudgetMs = 30_000;

    /// <summary>二件のテストの名簿</summary>
    private static readonly TestRoster Roster = new([AddTest, SubTest], [10, 10]);

    /// <summary>隔離 process の実行が 検出行列の行を残すのは 行列を求めた走行だけであること</summary>
    /// <param name="matrix">検出行列を求める走行か</param>
    /// <param name="rows">残る行の数</param>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    [Arguments(true, 1)]
    [Arguments(false, 0)]
    public async Task An_isolated_run_records_a_detection_row_only_when_the_matrix_is_requested(
        bool matrix,
        int rows
    )
    {
        var plan = new MutantPlan(
            new MutantId(1),
            new MutantExecution.Isolated([new TestIndex(0), new TestIndex(1)], BudgetMs)
        );
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(
                    WorkerContract.OutcomeKilled,
                    AddTest,
                    2,
                    1,
                    true,
                    [AddTest],
                    [AddTest, SubTest]
                )
            )
        );

        var execution = matrix
            ? await run.ExecuteDetectionMatrixAsync(Roster, plan)
            : await run.ExecuteAsync(Roster, plan);

        await Assert.That(execution.Result.Detections.Count).IsEqualTo(rows);
    }

    /// <summary>裏付けの欠けた応答で未判定にした変異の行は、その応答が挙げたテストの結果も観測に数えないこと</summary>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    public async Task An_unwitnessed_answer_leaves_every_test_of_the_row_unobserved()
    {
        var plan = new MutantPlan(
            new MutantId(1),
            new MutantExecution.Isolated([new TestIndex(0), new TestIndex(1)], BudgetMs)
        );
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.IsolatedAnswer(
                1,
                new WorkerResponse.RunCompleted(
                    WorkerContract.OutcomeKilled,
                    AddTest,
                    1,
                    1,
                    true,
                    [AddTest],
                    [AddTest]
                )
            )
        );

        var outcome = await run.IsolateMatrixAsync(Roster, plan);

        await Assert.That(outcome.Verdict is MutantVerdict.Unjudged).IsTrue();
        await Assert.That(outcome.Detection!.Failed).IsEmpty();
        await Assert.That(outcome.Detection.NotRun).IsEquivalentTo([new TestIndex(0), new(1)]);
    }
}
