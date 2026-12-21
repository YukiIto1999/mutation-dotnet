namespace Mutation.Infrastructure.Workers;

/// <summary>起動した host 一つの常駐メモリの定期の測定。破棄で止める</summary>
/// <remarks>
/// 測った最大は host ごとに持ち、run の応答まで終えた host の分だけを走行の必要量に入れる
/// 期限切れや異常終了で終わった host は暴走して常駐メモリが膨らんでいることがあり、その値を必要量に入れると後の host が一つずつしか起動しなくなる
/// 暴走した host が動いている間に使うメモリは、使えるメモリの実測の減りとして入場の判定に効く
/// </remarks>
public sealed class HostSampling : IDisposable
{
    /// <summary>常駐メモリを測る間隔</summary>
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>測る host の process id</summary>
    private readonly int processId;

    /// <summary>process id から、その process 木の常駐メモリの実測。測れなければ不在</summary>
    private readonly Func<int, long?> resident;

    /// <summary>run の応答まで終えた host の常駐メモリの最大の受け取り手</summary>
    private readonly Action<long> ran;

    /// <summary>定期の測定の timer</summary>
    private readonly Timer timer;

    /// <summary>この host の常駐メモリの最大。まだ測れていなければ 0</summary>
    private long peakBytes;

    /// <summary>測定の開始</summary>
    /// <param name="processId">測る host の process id</param>
    /// <param name="resident">process id から、その process 木の常駐メモリの実測。測れなければ不在</param>
    /// <param name="ran">run の応答まで終えた host の常駐メモリの最大の受け取り手。測れなかった host なら 0 を受ける</param>
    internal HostSampling(int processId, Func<int, long?> resident, Action<long> ran)
    {
        this.processId = processId;
        this.resident = resident;
        this.ran = ran;
        timer = new Timer(_ => Observe(), null, TimeSpan.Zero, SampleInterval);
    }

    /// <summary>host が run の応答まで終えたことの記録。最後にもう一度測り、この host の最大を走行の必要量の根拠にする</summary>
    public void Ran()
    {
        Observe();
        ran(Interlocked.Read(ref peakBytes));
    }

    /// <inheritdoc />
    public void Dispose() => timer.Dispose();

    /// <summary>最大の、より大きな値への引き上げ</summary>
    /// <param name="peak">引き上げる最大</param>
    /// <param name="bytes">新しく測った値</param>
    internal static void Raise(ref long peak, long bytes)
    {
        var seen = Interlocked.Read(ref peak);
        while (bytes > seen)
        {
            var exchanged = Interlocked.CompareExchange(ref peak, bytes, seen);
            if (exchanged == seen)
            {
                return;
            }

            seen = exchanged;
        }
    }

    /// <summary>一回の測定の結果の、この host の最大への反映</summary>
    private void Observe()
    {
        if (resident(processId) is { } bytes)
        {
            Raise(ref peakBytes, bytes);
        }
    }
}
