using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>全テストが成功しなかった基準観測の理由</summary>
internal static class BaselineFailure
{
    /// <summary>成功しなかったテストのうち失敗の記述を添えて並べる件数の上限</summary>
    private const int DescribedFailures = 3;

    /// <summary>成功しなかったテストのうち名前を並べる件数の上限</summary>
    private const int NamedFailures = 50;

    /// <summary>成功しなかったテストの名前と失敗の記述を含む理由</summary>
    /// <param name="tests">基準観測のテスト結果</param>
    /// <param name="original">元の成果物の観測か(偽なら全変異が不活性な成果物の観測)</param>
    /// <returns>成功しなかったテストの名前と失敗の記述(全テストが成功したときは不在)</returns>
    internal static string? Describe(IReadOnlyList<WorkerTestResult> tests, bool original)
    {
        var failed = tests.Where(test => !test.Passed).ToList();
        if (failed.Count == 0)
        {
            return null;
        }

        var phase = original ? "original" : "inactive";
        // 一行目だけを写す報告でも原因を追えるように名前を一行目に並べてから失敗の記述を続ける構成
        var names = string.Join(", ", failed.Take(NamedFailures).Select(test => test.Name));
        var rest =
            failed.Count > NamedFailures ? $" (and {failed.Count - NamedFailures} more)" : "";
        var described = failed
            .Take(DescribedFailures)
            .Select(test =>
                $"{test.Id} ({test.Name}): {test.Failure ?? "the runner reported no failure text"}"
            );
        return $"{phase} baseline did not pass {failed.Count} of {tests.Count} tests: {names}{rest}\n{string.Join("\n", described)}";
    }
}
