using Mutation.Domain;
using Mutation.Infrastructure.Processes;

namespace Mutation.Infrastructure.Workers;

/// <summary>host の起動を、実測したメモリが足りるまで待たせる入場の管理</summary>
/// <remarks>
/// host 一つ分の必要量は、変異のない全テストの実行で測った常駐メモリの最大にする。最初の変異を走らせる前に分かり、暴走して膨らんだ変異の値に引きずられない
/// 入場の判定と枠の確保は一つずつ行うので、同時に入場を求めた host が同じ空きを見て重なることはない
/// 入場済みの host がまだメモリを使い切っていない可能性を考え、空きが入場済みの全 host と次の一つの必要量に満たない間は待つ
/// 使えるメモリか必要量を測れない機では WorkerLanes の判定どおり待たせない
/// 出番の前に起動した host の枠は仮の枠で、空きを待つ host があれば返させる。仮の枠を持つ host の出番は、待っている host が終わるまで来ないことがあり、返させないと誰も進まない
/// </remarks>
/// <param name="hostPeakBytes">host 一つ分の必要量。測れなければ不在</param>
/// <param name="available">今使える物理メモリの実測。測れなければ不在</param>
public sealed class MemoryAdmission(long? hostPeakBytes, Func<long?> available) : IDisposable
{
    /// <summary>入場を確かめ直す間隔</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>入場の判定と枠の確保を一つずつにする排他</summary>
    private readonly SemaphoreSlim admitting = new(1, 1);

    /// <summary>入場を認め、まだ Exit していない host の数</summary>
    private int running;

    /// <summary>仮の枠を持つ host を止めて枠を返させる手続き。仮の枠が無ければ不在</summary>
    private Func<Task>? giveUpAhead;

    /// <summary>この機の /proc と cgroup を読む入場の管理</summary>
    /// <param name="hostPeakBytes">host 一つ分の必要量。測れなければ不在</param>
    public MemoryAdmission(long? hostPeakBytes)
        : this(hostPeakBytes, HostMemory.AvailableBytes) { }

    /// <summary>メモリが足りるまでの待機と、入場の枠の確保。足りなければ仮の枠を返させる。入場したら、例外を含む host の終わりに必ず Exit を呼ぶ</summary>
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
                if (WorkerLanes.Admits(Volatile.Read(ref running), available(), hostPeakBytes))
                {
                    Interlocked.Increment(ref running);
                    return true;
                }
            }
            finally
            {
                admitting.Release();
            }

            if (Interlocked.Exchange(ref giveUpAhead, null) is { } giveUp)
            {
                await giveUp().ConfigureAwait(false);
                continue;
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
            if (!WorkerLanes.Admits(Volatile.Read(ref running), available(), hostPeakBytes))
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

    /// <summary>待たずに入場できるときだけの、出番の前に起動する host の仮の枠の確保</summary>
    /// <param name="giveUp">host を止めて Exit を呼ぶ手続き。空きを待つ host があるときに一度だけ呼ぶ。出番が来た後なら何もしない</param>
    /// <returns>入場したら真</returns>
    public bool TryEnterAhead(Func<Task> giveUp)
    {
        if (!TryEnter())
        {
            return false;
        }

        Volatile.Write(ref giveUpAhead, giveUp);
        return true;
    }

    /// <summary>入場した host の終わりの記録と、枠の返却</summary>
    public void Exit() => Interlocked.Decrement(ref running);

    /// <inheritdoc />
    public void Dispose() => admitting.Dispose();
}
