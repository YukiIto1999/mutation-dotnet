namespace Mutation.Infrastructure.Processes;

/// <summary>process 木一つについて常駐メモリの最大の定期測定と課した上限の見張り(破棄で停止)</summary>
/// <remarks>
/// 測った最大は process 木ごとに持つ値
/// 測定と通知は一つずつ行い破棄が戻った後には通知しない仕組み
/// 通知先が止める process の番号が破棄の後には別の process の番号になる可能性
/// process は次の測定までに上限を超えて確保できるので上限は厳密な割り当てではなく際限のない確保を止めるためのもの
/// 測定の間に起動して終わった子孫と終わった子孫の最後の測定より後の確保はいずれも数えられないもの
/// 常駐メモリを測れない機では最大も上限の超過も観測の対象外
/// </remarks>
internal sealed class HostSampling : IDisposable
{
    /// <summary>
    /// 常駐メモリを測る間隔
    /// 際限なく確保する process が次の測定までに増やす量を抑えるための間隔
    /// </summary>
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>測定・通知・破棄を一つずつにする排他</summary>
    private readonly Lock gate = new();

    /// <summary>process 木についてここまでの常駐メモリの最大を実測する関数(測れなければ戻り値は不在)</summary>
    private readonly Func<long?> footprint;

    /// <summary>上限を超えたときの一度だけの通知先</summary>
    private readonly Action exceed;

    /// <summary>定期の測定の timer</summary>
    private readonly Timer timer;

    /// <summary>課した上限(課していなければ不在)</summary>
    private readonly long? limitBytes;

    /// <summary>測った常駐メモリの最大(まだ測れていなければ不在)</summary>
    private long? peakBytes;

    /// <summary>上限を超えて通知したか</summary>
    private bool exceeded;

    /// <summary>測定を止めたか</summary>
    private bool disposed;

    /// <summary>測定の開始</summary>
    /// <param name="footprint">process 木の常駐メモリについてここまでの最大を実測する関数(測れなければ戻り値は不在)</param>
    /// <param name="limitBytes">課す上限(課さなければ不在)</param>
    /// <param name="exceed">上限を超えたときの一度だけの通知先</param>
    internal HostSampling(Func<long?> footprint, long? limitBytes, Action exceed)
    {
        this.footprint = footprint;
        this.exceed = exceed;
        this.limitBytes = limitBytes;
        timer = new Timer(_ => Sample(), null, TimeSpan.Zero, SampleInterval);
    }

    /// <summary>
    /// 超えて通知した上限(超えていなければ不在)
    /// 通知の途中なら通知の終わりを待って返す上限
    /// </summary>
    internal long? Exceeded
    {
        get
        {
            lock (gate)
            {
                return exceeded ? limitBytes : null;
            }
        }
    }

    /// <summary>
    /// もう一度測ってからのここまでの常駐メモリの最大
    /// この測定では上限は確認の対象外
    /// </summary>
    /// <returns>最大の byte 数(一度も測れなければ不在)</returns>
    internal long? MeasurePeak()
    {
        lock (gate)
        {
            _ = Observe();
            return peakBytes;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
        }

        timer.Dispose();
    }

    /// <summary>定期の一回の測定と上限の見張り(前の測定が続いていれば今回は見送り)</summary>
    private void Sample()
    {
        if (!gate.TryEnter())
        {
            return;
        }

        try
        {
            if (!exceeded && Observe() > limitBytes)
            {
                exceeded = true;
                exceed();
            }
        }
        finally
        {
            gate.Exit();
        }
    }

    /// <summary>一回の測定と最大への反映(排他の中での呼び出し)</summary>
    private long? Observe()
    {
        if (disposed || footprint() is not { } bytes)
        {
            return null;
        }

        peakBytes = Math.Max(peakBytes ?? 0, bytes);
        return bytes;
    }
}
