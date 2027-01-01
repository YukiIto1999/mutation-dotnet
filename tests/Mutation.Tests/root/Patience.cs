namespace Mutation.Tests;

/// <summary>必ず起こるはずの出来事を実時間で待つ上限</summary>
/// <remarks>
/// 通る検査は出来事が起きた時点で進むため値の役割は起こらなかったことを知らせるまでの時間の指定に限定
/// 上限は並列に走る他の検査と混んだ機に負けない長さに設定
/// 処理の速さの検査には不使用
/// </remarks>
internal static class Patience
{
    /// <summary>process の起動と終了・応答・別の thread の進行を待つ上限</summary>
    public static TimeSpan Limit { get; } = TimeSpan.FromMinutes(5);
}
