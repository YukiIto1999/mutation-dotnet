namespace Mutation.Domain;

/// <summary>新規 host をもう一つ起動してよいかの、実測したメモリに基づく判定</summary>
/// <remarks>
/// 同時に起動する host の上限は CPU から決めた lane 数と隔離の本数が先に絞る。ここでは、その上限の内で、メモリが足りない機に host を重ねないために起動を待たせる
/// 証拠は二つの実測である。今使える物理メモリ(cgroup の上限と現在量、機の MemAvailable の小さい方)と、この走行で終わった host が子 process まで含めて使った常駐メモリの最大
/// 使えるメモリを測れない機では、メモリを根拠に止めない。測れる機で host 一つ分の必要量がまだ分からなければ、一つずつ起動する
/// 動いている host が一つもなければ必ず起動させ、走行が進まなくなることはない。OOM で落ちた host の判定は、この判定と無関係に、検出に数えない
/// </remarks>
public static class WorkerLanes
{
    /// <summary>新規 host の起動を今認めるか</summary>
    /// <param name="running">今動いている、または起動を認めた新規 host の数</param>
    /// <param name="availableBytes">今使える物理メモリの実測。測れなければ不在</param>
    /// <param name="hostPeakBytes">この走行で終わった新規 host が子 process まで含めて使った常駐メモリの最大の実測。まだ終わった host が無ければ不在</param>
    /// <returns>最初の一つ、空きを測れない場合、または起動を許した全 host と次の一つが同時に最大値まで使える場合に真</returns>
    public static bool Admits(int running, long? availableBytes, long? hostPeakBytes) =>
        running == 0 || availableBytes is not { } available
        || (hostPeakBytes is > 0 and var peak && available / peak >= (long)running + 1);
}
