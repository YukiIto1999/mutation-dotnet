using Mutation.Domain;
using Mutation.Infrastructure.Processes;

namespace Mutation.Infrastructure.Workers;

/// <summary>実測したメモリが足りるまで host の起動を待たせる入場の管理</summary>
/// <remarks>
/// host 一つ分の必要量は変異のない全テストの実行で測った常駐メモリの最大
/// 最初の変異を走らせる前に分かり暴走して膨らんだ変異の値に引きずられない必要量
/// 入場の判定と枠の確保は一つずつ行うので同時に入場を求めた host が同じ空きを見て重なることなし
/// 入場済みの host がまだメモリを使い切っていない可能性を考え空きが入場済みの全 host と次の一つの必要量に満たない間は待機
/// 使えるメモリか必要量を測れない機では WorkerLanes の判定どおり待機なし
/// 出番の前に起動した host の枠は空きを待つ host があれば返させる仮の枠
/// 仮の枠を持つ host の出番が待っている host の終了まで来ない場合あり
/// その場合は仮の枠を返させない限り誰も進めない状態
/// </remarks>
/// <param name="hostPeakBytes">host 一つ分の必要量(測れなければ不在)</param>
/// <param name="available">今使える物理メモリの実測(測れなければ不在)</param>
public sealed class MemoryAdmission(long? hostPeakBytes, Func<long?> available) : IDisposable
{
    /// <summary>入場を確かめ直す間隔</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>入場の判定と枠の確保を一つずつにする排他</summary>
    private readonly SemaphoreSlim admitting = new(1, 1);

    /// <summary>入場を認めた後まだ Exit していない host の数</summary>
    private int running;

    /// <summary>仮の枠を持つ host を止めて枠を返させる手続き(仮の枠が無ければ不在)</summary>
    private Func<Task>? giveUpAhead;

    /// <summary>この機の /proc と cgroup を読む入場の管理</summary>
    /// <param name="hostPeakBytes">host 一つ分の必要量(測れなければ不在)</param>
    public MemoryAdmission(long? hostPeakBytes)
        : this(hostPeakBytes, HostMemory.AvailableBytes) { }

    /// <summary>
    /// メモリが足りるまでの待機と入場の枠の確保
    /// メモリが足りなければ仮の枠を返させる処理
    /// 入場したら例外を含む host の終わりに必ず行う Exit の呼び出し
    /// </summary>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>入場したら真(取り消しで待ちを抜けたら偽)</returns>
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

    /// <summary>
    /// 待たずに入場できるときだけの枠の確保
    /// 入場したら EnterAsync と同じく Exit の呼び出し
    /// </summary>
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

    /// <summary>出番の前に起動する host の仮の枠の確保(待たずに入場できるときだけ)</summary>
    /// <param name="giveUp">
    /// host を止めて Exit を呼ぶ手続き
    /// 空きを待つ host があるときに一度だけの呼び出し
    /// 出番が来た後なら処理なし
    /// </param>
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

    /// <summary>入場した host の終わりの記録と枠の返却</summary>
    public void Exit() => Interlocked.Decrement(ref running);

    /// <inheritdoc />
    public void Dispose() => admitting.Dispose();
}
