namespace Mutation.Infrastructure.Processes;

/// <summary>process 木一つの常駐メモリの最大の定期の測定と、課した上限の見張り。破棄で止める</summary>
/// <remarks>
/// 測った最大は process 木ごとに持つ。測定と通知は一つずつ行い、破棄が戻った後には通知しない。通知先が止める process は、破棄の後には別の process の番号になり得る
/// process は次の測定までに上限を超えて確保できるので、上限は際限のない確保を止めるためのもので、厳密な割り当てではない
/// 測定の間に起動して終わった子孫と、終わった子孫の最後の測定より後の確保は数えられない
/// 常駐メモリを測れない機では、最大も上限の超過も観測しない
/// </remarks>
internal sealed class HostSampling : IDisposable
{
    /// <summary>常駐メモリを測る間隔。際限なく確保する process が次の測定までに増やす量を抑える</summary>
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>測定、通知、破棄を一つずつにする排他</summary>
    private readonly Lock gate = new();

    /// <summary>process 木の、ここまでの常駐メモリの最大の実測。測れなければ不在</summary>
    private readonly Func<long?> footprint;

    /// <summary>上限を超えたときの一度だけの通知先</summary>
    private readonly Action exceed;

    /// <summary>定期の測定の timer</summary>
    private readonly Timer timer;

    /// <summary>課した上限。課していなければ不在</summary>
    private readonly long? limitBytes;

    /// <summary>測った常駐メモリの最大。まだ測れていなければ不在</summary>
    private long? peakBytes;

    /// <summary>上限を超えて通知したか</summary>
    private bool exceeded;

    /// <summary>測定を止めたか</summary>
    private bool disposed;

    /// <summary>測定の開始</summary>
    /// <param name="footprint">process 木の、ここまでの常駐メモリの最大の実測。測れなければ不在</param>
    /// <param name="limitBytes">課す上限。課さなければ不在</param>
    /// <param name="exceed">上限を超えたときの一度だけの通知先</param>
    internal HostSampling(Func<long?> footprint, long? limitBytes, Action exceed)
    {
        this.footprint = footprint;
        this.exceed = exceed;
        this.limitBytes = limitBytes;
        timer = new Timer(_ => Sample(), null, TimeSpan.Zero, SampleInterval);
    }

    /// <summary>超えて通知した上限。超えていなければ不在。通知の途中なら、その終わりを待って返す</summary>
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

    /// <summary>もう一度測ってからの、ここまでの常駐メモリの最大。この測定では上限を見ない</summary>
    /// <returns>最大の byte 数。一度も測れなければ不在</returns>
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

    /// <summary>定期の一回の測定と、上限の見張り。前の測定が続いていれば飛ばす</summary>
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

    /// <summary>一回の測定と、最大への反映。排他の中で呼ぶ</summary>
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
