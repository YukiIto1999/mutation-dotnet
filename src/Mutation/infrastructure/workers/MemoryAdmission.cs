using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>新規 host の起動を、実測したメモリが足りるまで待たせる入場の管理</summary>
/// <remarks>
/// 起動した host の常駐メモリを子 process まで含めて一定間隔で測り、run の応答まで終えた host の測定から host 一つ分の必要量を決める
/// 入場の判定と枠の確保は一つずつ行うので、同時に入場を求めた host が同じ空きを見て重なることはない
/// 入場済みの host がまだメモリを使い切っていない可能性を考え、空きが入場済みの全 host と次の一つの推定最大量に満たない間は待つ
/// 使えるメモリを測れない機では WorkerLanes の判定どおり待たせない
/// </remarks>
/// <param name="available">今使える物理メモリの実測。測れなければ不在</param>
/// <param name="resident">process id から、その process 木の常駐メモリの実測。測れなければ不在</param>
public sealed class MemoryAdmission(Func<long?> available, Func<int, long?> resident) : IDisposable
{
    /// <summary>入場を確かめ直す間隔</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>host の常駐メモリを測る間隔</summary>
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>入場の判定と枠の確保を一つずつにする排他</summary>
    private readonly SemaphoreSlim admitting = new(1, 1);

    /// <summary>入場を認め、まだ Exit していない host の数</summary>
    private int running;

    /// <summary>この走行の host の常駐メモリの最大。まだ測っていなければ 0</summary>
    private long observedPeakBytes;

    /// <summary>run の応答まで終えた host があるか。1 なら真</summary>
    private int measured;

    /// <summary>この機の /proc と cgroup を読む入場の管理</summary>
    public MemoryAdmission()
        : this(HostMemory.AvailableBytes, HostMemory.TreeResidentBytes) { }

    /// <summary>この走行で run の応答まで終えた host の常駐メモリの最大の実測。そのような host が無ければ不在</summary>
    /// <remarks>起動直後や起動に失敗した host の小さな値で必要量を見積もらないよう、テストを走らせ終えた host が出るまでは値を示さない</remarks>
    public long? HostPeakBytes =>
        Volatile.Read(ref measured) == 1 && Interlocked.Read(ref observedPeakBytes) is > 0 and var peak ? peak : null;

    /// <summary>メモリが足りるまでの待機と、入場の枠の確保。入場したら、例外を含む host の終わりに必ず Exit を呼ぶ</summary>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>入場したら真、取り消しで待ちを抜けたら偽</returns>
    public async Task<bool> EnterAsync(CancellationToken cancellation)
    {
        while (true)
        {
            try
            {
                await admitting.WaitAsync(cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            try
            {
                if (WorkerLanes.Admits(Volatile.Read(ref running), available(), HostPeakBytes))
                {
                    Interlocked.Increment(ref running);
                    return true;
                }
            }
            finally
            {
                admitting.Release();
            }

            try
            {
                await Task.Delay(RetryInterval, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
    }

    /// <summary>待たずに入場できるときだけの枠の確保。入場したら EnterAsync と同じく Exit を呼ぶ</summary>
    /// <returns>入場したら真</returns>
    public bool TryEnter()
    {
        if (!admitting.Wait(0))
        {
            return false;
        }

        try
        {
            if (!WorkerLanes.Admits(Volatile.Read(ref running), available(), HostPeakBytes))
            {
                return false;
            }

            Interlocked.Increment(ref running);
            return true;
        }
        finally
        {
            admitting.Release();
        }
    }

    /// <summary>入場した host の終わりの記録と、枠の返却</summary>
    public void Exit() => Interlocked.Decrement(ref running);

    /// <summary>起動した host の常駐メモリの定期の測定の開始。返した値の破棄で止める</summary>
    /// <param name="processId">host の process id</param>
    /// <returns>測定を止める破棄</returns>
    public IDisposable Sample(int processId) => new HostSampling(this, processId);

    /// <summary>host が run の応答まで終えたことの記録。最後にもう一度測り、この走行の必要量の根拠にする</summary>
    /// <param name="processId">host の process id</param>
    public void Ran(int processId)
    {
        Observe(processId);
        Volatile.Write(ref measured, 1);
    }

    /// <inheritdoc />
    public void Dispose() => admitting.Dispose();

    /// <summary>一回の測定の結果の、最大への反映</summary>
    private void Observe(int processId)
    {
        if (resident(processId) is not { } bytes)
        {
            return;
        }

        var seen = Interlocked.Read(ref observedPeakBytes);
        while (bytes > seen)
        {
            var exchanged = Interlocked.CompareExchange(ref observedPeakBytes, bytes, seen);
            if (exchanged == seen)
            {
                return;
            }

            seen = exchanged;
        }
    }

    /// <summary>host 一つの常駐メモリの定期の測定。破棄で止める</summary>
    /// <param name="owner">測定の結果を集める入場の管理</param>
    /// <param name="processId">測る host の process id</param>
    private sealed class HostSampling(MemoryAdmission owner, int processId) : IDisposable
    {
        /// <summary>定期の測定の timer</summary>
        private readonly Timer timer = new(_ => owner.Observe(processId), null, TimeSpan.Zero, SampleInterval);

        /// <inheritdoc />
        public void Dispose() => timer.Dispose();
    }
}
