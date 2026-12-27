namespace Mutation.Tests;

/// <summary>子が発生時に記録した proc stat による生存確認</summary>
internal static class ChildStat
{
    /// <summary>proc stat の状態から数えた起動時刻の列の位置</summary>
    private const int StartTimeOffset = 19;

    /// <summary>PID が再利用されても元の子だけを判定する生存確認</summary>
    /// <param name="originalStat">子の発生時に記録した proc stat</param>
    /// <returns>同じ起動時刻を持つ子が zombie ではない状態で残る場合に true</returns>
    internal static async Task<bool> StillRunningAsync(string originalStat)
    {
        var pid = originalStat[..originalStat.IndexOf(' ', StringComparison.Ordinal)];
        var currentStat = $"/proc/{pid}/stat";
        var startTime = StatFields(originalStat)[StartTimeOffset];
        using var grace = new CancellationTokenSource(Patience.Limit);
        while (!grace.IsCancellationRequested)
        {
            try
            {
                var fields = StatFields(await File.ReadAllTextAsync(currentStat));
                if (fields[StartTimeOffset] != startTime || fields[0] is "Z" or "X")
                {
                    return false;
                }
            }
            catch (IOException) when (!File.Exists(currentStat))
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        return true;
    }

    /// <summary>任意の括弧を含み得る executable 名を除いた proc stat の状態以降の列</summary>
    /// <param name="stat">proc stat の一行</param>
    /// <returns>第 3 欄の状態から始まる列</returns>
    private static string[] StatFields(string stat) =>
        stat[(stat.LastIndexOf(") ", StringComparison.Ordinal) + 2)..].Split(' ');
}
