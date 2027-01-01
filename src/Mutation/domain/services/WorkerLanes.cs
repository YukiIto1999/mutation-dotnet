namespace Mutation.Domain;

/// <summary>実測したメモリに基づいて host をもう一つ起動してよいかを判定する処理</summary>
/// <remarks>
/// 同時に起動する host の上限を先に絞るのは CPU から決めた lane 数と隔離の本数
/// ここではその上限の内でメモリが足りない機に host を重ねないための起動待ち
/// 証拠は二つの実測
/// 今使える物理メモリ (cgroup の各段の memory.max と memory.high までの残りと機の MemAvailable の最も小さい値)
/// 変異のない全テストの実行が子 process まで含めて使った常駐メモリの最大
/// どちらかを測れない機ではメモリを根拠にした起動の停止なし
/// 動いている host が一つもなければ必ず起動させるので走行が進まなくなることのない仕組み
/// OOM で落ちた host の判定はこの判定と無関係に検出に数えない扱い
/// </remarks>
public static class WorkerLanes
{
    /// <summary>host の起動を今認めるか</summary>
    /// <param name="running">今動いているか起動を認めた host の数</param>
    /// <param name="availableBytes">今使える物理メモリの実測(測れなければ不在)</param>
    /// <param name="hostPeakBytes">変異のない全テストの実行が子 process まで含めて使った常駐メモリの最大の実測(測れなければ不在)</param>
    /// <returns>最初の一つの場合かどちらかを測れない場合か起動を許した全 host と次の一つが同時に最大値まで使える場合に真</returns>
    public static bool Admits(int running, long? availableBytes, long? hostPeakBytes) =>
        running == 0
        || availableBytes is not { } available
        || hostPeakBytes is not > 0
        || available / hostPeakBytes.Value >= (long)running + 1;
}
