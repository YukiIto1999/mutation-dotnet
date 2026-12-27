using Mutation.Platform;

namespace Mutation.Worker;

/// <summary>UID 選択のない走査で得た結果と対照の名簿との照合</summary>
public static class PlatformRoster
{
    /// <summary>対照の各 UID に一件ずつ帰属する全件走査の最終結果</summary>
    /// <param name="expected">対照で発見したテストの UID</param>
    /// <param name="run">打ち切りのない一回の走査</param>
    /// <returns>UID から実行時の最終通知への対応</returns>
    /// <exception cref="InvalidOperationException">名簿の不一致または実行基盤の異常</exception>
    public static Dictionary<string, PlatformEvent> Results(
        IReadOnlyList<string> expected,
        PlatformRun run
    )
    {
        if (run.Stuck || run.Faults.Count != 0)
        {
            throw new InvalidOperationException(
                $"incomplete platform run: {string.Join(" / ", run.Faults)}"
            );
        }

        var roster = expected.ToHashSet(StringComparer.Ordinal);
        if (
            roster.Count == 0
            || roster.Count != expected.Count
            || roster.Any(string.IsNullOrWhiteSpace)
        )
        {
            throw new InvalidOperationException("invalid full test roster");
        }

        var results = new Dictionary<string, PlatformEvent>(roster.Count, StringComparer.Ordinal);
        HashSet<string>? discoveries = null;
        foreach (var update in run.Events)
        {
            Record(roster, results, ref discoveries, update);
        }
        if (results.Count != expected.Count)
        {
            throw new InvalidOperationException(
                $"missing terminal result for baseline roster UID '{expected.First(id => !results.ContainsKey(id))}'"
            );
        }
        return results;
    }

    internal static void Record(
        HashSet<string> roster,
        Dictionary<string, PlatformEvent> results,
        ref HashSet<string>? discoveries,
        PlatformEvent update
    )
    {
        if (!roster.Contains(update.Uid))
        {
            throw new InvalidOperationException(
                $"unexpected test UID '{update.Uid}' outside the baseline roster"
            );
        }
        switch (update.State)
        {
            case "discovered" when !(discoveries ??= new(StringComparer.Ordinal)).Add(update.Uid):
                throw new InvalidOperationException(
                    $"duplicate test UID '{update.Uid}' in the platform roster"
                );
            case "discovered" or "in-progress" or "":
                break;
            case "passed" or "failed" or "timed-out" or "error":
                AddResult(results, update);
                break;
            default:
                throw new InvalidOperationException(
                    $"incomplete platform roster: '{update.Uid}' was '{update.State}'"
                );
        }
    }

    /// <summary>同じテストに二度の最終結果を許さない完了通知の記録</summary>
    /// <param name="results">最終結果の記録先</param>
    /// <param name="update">成功か失敗に確定した実行通知</param>
    private static void AddResult(Dictionary<string, PlatformEvent> results, PlatformEvent update)
    {
        if (!results.TryAdd(update.Uid, update))
        {
            throw new InvalidOperationException(
                $"duplicate terminal result for test UID '{update.Uid}'"
            );
        }
    }
}
