using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>三件の名簿を発見し、一括実行一回で全テストに答える台本の worker の答え</summary>
internal static class BatchSuiteScript
{
    /// <summary>台本の worker が発見する名簿</summary>
    internal static readonly string[] Roster = ["Calc.A", "Calc.B", "Calc.C"];

    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    internal const double BudgetMs = 30_000;

    /// <summary>台本が一括実行の所要時間として返す値</summary>
    internal const double BatchMs = 42;

    /// <summary>名簿を発見する答え</summary>
    internal static (string Key, WorkerResponse Answer) Discovered =>
        ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(Roster));

    /// <summary>与えた識別子の順に全テストの成功を返す一括実行の答え</summary>
    /// <param name="ids">結果に並べる識別子</param>
    /// <returns>台本の一件</returns>
    internal static (string Key, WorkerResponse Answer) Batch(params string[] ids) =>
        (
            ScriptedWorkerRun.BatchBaselineKey,
            new WorkerResponse.Baselined(
                [.. ids.Select(id => Observed(id, WorkerContract.StatusPassed))],
                [],
                BatchMs
            )
        );

    /// <summary>worker が返す一テストの観測</summary>
    /// <param name="id">テストの識別子</param>
    /// <param name="status">状態名</param>
    /// <returns>被覆を持たない一括実行の観測</returns>
    internal static WorkerTestResult Observed(string id, string status) =>
        new(id, id, 1, status, [], 0, []);
}
