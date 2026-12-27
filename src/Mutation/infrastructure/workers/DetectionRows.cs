using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>run の応答から検出行列の一行への変換</summary>
public static class DetectionRows
{
    /// <summary>実行を求めたテスト列と run の応答からの検出行列の一行の導出</summary>
    /// <param name="order">run に実行を求めたテスト連番の列</param>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="response">時間切れや process 終了では不在の run の応答</param>
    /// <returns>全件の記録がない応答では全テストを未実行とする失敗と未実行のテストの記録</returns>
    public static DetectionRow From(
        IReadOnlyList<TestIndex> order,
        TestRoster roster,
        WorkerResponse? response
    )
    {
        if (
            response
            is not WorkerResponse.RunCompleted
            {
                FailedTestIds: { } failedIds,
                CompletedTestIds: { } completedIds
            }
        )
        {
            return new DetectionRow(order, [], order);
        }

        var byId = new Dictionary<string, TestIndex>(order.Count, StringComparer.Ordinal);
        foreach (var index in order)
        {
            byId.TryAdd(roster.Id(index), index);
        }

        var completed = completedIds.ToHashSet(StringComparer.Ordinal);
        var failed = failedIds.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
        var notRun = order.Where(index => !completed.Contains(roster.Id(index))).ToArray();
        return new DetectionRow(order, failed, notRun);
    }
}
