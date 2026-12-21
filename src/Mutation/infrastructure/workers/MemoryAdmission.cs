using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>新規 host の起動を、実測したメモリが足りるまで待たせる入場の管理</summary>
/// <remarks>
/// 起動した host の常駐メモリを子 process まで含めて一定間隔で測り、run の応答まで終えた host の最大だけから host 一つ分の必要量を決める
/// 期限切れや異常終了で終わった host の最大は入れず、暴走して膨らんだ一件の値で後の host が一つずつしか起動しなくなるのを防ぐ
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

    /// <summary>入場の判定と枠の確保を一つずつにする排他</summary>
    private readonly SemaphoreSlim admitting = new(1, 1);

    /// <summary>入場を認め、まだ Exit していない host の数</summary>
    private int running;

    /// <summary>この走行で run の応答まで終えた host の常駐メモリの最大。まだ測っていなければ 0</summary>
    private long observedPeakBytes;

    /// <summary>この機の /proc と cgroup を読む入場の管理</summary>
    public MemoryAdmission()
        : this(HostMemory.AvailableBytes, HostMemory.TreeResidentBytes) { }

    /// <summary>この走行で run の応答まで終えた host の常駐メモリの最大の実測。そのような host が無ければ不在</summary>
    /// <remarks>起動直後や起動に失敗した host の小さな値で必要量を見積もらないよう、テストを走らせ終えた host が出るまでは値を示さない</remarks>
    public long? HostPeakBytes => Interlocked.Read(ref observedPeakBytes) is > 0 and var peak ? peak : null;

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
    /// <returns>この host の測定。host が run の応答まで終えたら Ran を呼ぶ</returns>
    public HostSampling Sample(int processId) => new(processId, resident, Ran);

    /// <inheritdoc />
    public void Dispose() => admitting.Dispose();

    /// <summary>run の応答まで終えた host の常駐メモリの最大の、この走行の必要量への反映</summary>
    /// <param name="hostPeakBytes">その host の常駐メモリの最大。測れなかった host なら 0</param>
    private void Ran(long hostPeakBytes) => HostSampling.Raise(ref observedPeakBytes, hostPeakBytes);
}
