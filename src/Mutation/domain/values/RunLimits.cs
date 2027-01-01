namespace Mutation.Domain;

/// <summary>子 process を止める上限</summary>
/// <param name="Timeout">実行時間の期限</param>
/// <param name="MemoryBytes">process 木の常駐メモリの上限(課さなければ不在)</param>
public sealed record RunLimits(TimeSpan Timeout, long? MemoryBytes = null)
{
    /// <summary>どの上限も課さない指定</summary>
    public static RunLimits None { get; } = new(System.Threading.Timeout.InfiniteTimeSpan);
}
