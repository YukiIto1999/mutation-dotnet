namespace Mutation.Domain;

/// <summary>host をもう一つ起動してよいかの、実測したメモリに基づく判定</summary>
/// <remarks>
/// 同時に起動する host の上限は CPU から決めた lane 数と隔離の本数が先に絞る。ここでは、その上限の内で、メモリが足りない機に host を重ねないために起動を待たせる
/// 証拠は二つの実測である。今使える物理メモリ (cgroup の各段の memory.max と memory.high までの残り、機の MemAvailable の最も小さい値) と、変異のない全テストの実行が子 process まで含めて使った常駐メモリの最大
/// どちらかを測れない機では、メモリを根拠に止めない
/// 動いている host が一つもなければ必ず起動させ、走行が進まなくなることはない。OOM で落ちた host の判定は、この判定と無関係に、検出に数えない
/// </remarks>
public static class WorkerLanes
{
    /// <summary>host の起動を今認めるか</summary>
    /// <param name="running">今動いている、または起動を認めた host の数</param>
    /// <param name="availableBytes">今使える物理メモリの実測。測れなければ不在</param>
    /// <param name="hostPeakBytes">変異のない全テストの実行が子 process まで含めて使った常駐メモリの最大の実測。測れなければ不在</param>
    /// <returns>最初の一つ、どちらかを測れない場合、または起動を許した全 host と次の一つが同時に最大値まで使える場合に真</returns>
    public static bool Admits(int running, long? availableBytes, long? hostPeakBytes) =>
        running == 0
        || availableBytes is not { } available
        || hostPeakBytes is not > 0
        || available / hostPeakBytes.Value >= (long)running + 1;
}
