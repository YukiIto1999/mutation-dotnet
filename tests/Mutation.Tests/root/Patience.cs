namespace Mutation.Tests;

/// <summary>必ず起こるはずの出来事を、実時間で待つ上限</summary>
/// <remarks>
/// 通る検査は出来事が起きた時点で進むので、値が決めるのは、起こらなかったことを知らせるまでの時間だけである。
/// 並列に走る他の検査と混んだ機に負けない長さにし、処理の速さの検査には使わない
/// </remarks>
internal static class Patience
{
    /// <summary>process の起動と終了、応答、別の thread の進行を待つ上限</summary>
    public static TimeSpan Limit { get; } = TimeSpan.FromMinutes(5);
}
