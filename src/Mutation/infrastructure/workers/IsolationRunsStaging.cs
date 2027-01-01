using System.Diagnostics.CodeAnalysis;
using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>次の隔離実行の worker を前の実行の間に起動して初期化しておく段取り</summary>
/// <remarks>
/// 新規 process の起動・assembly の読み込み・テストの発見は前の変異のテストと並行
/// 次の変異のテストは前の実行が終わるまで開始を保留
/// 先に起動した worker が占めるのは同時本数とメモリの枠一つ
/// 枠が空いていなければ先行起動なし
/// 出番の前に別の worker がメモリの枠を待ったときの先行起動分の停止と枠の明け渡し
/// lane が一つのときだけの先行起動
/// </remarks>
public sealed partial class IsolationRuns
{
    /// <summary>先に起動した worker の排他</summary>
    private readonly Lock staging = new();

    /// <summary>先に起動した worker とそれが活性化した変異の連番</summary>
    private (int MutantId, Task<Started> Ready)? staged;

    /// <summary>
    /// 次に走らせる計画の worker の先行起動
    /// 取り消し済みか既に先行起動した worker があるか枠が空いていなければ処理なし
    /// </summary>
    /// <param name="plan">次に走らせる計画</param>
    /// <param name="cancellation">取り消しの要求</param>
    public void Prepare(MutantPlan plan, CancellationToken cancellation)
    {
        lock (staging)
        {
            if (
                cancellation.IsCancellationRequested
                || staged is not null
                || plan.Execution is not MutantExecution.Isolated
                || !gate.Wait(0, CancellationToken.None)
            )
                return;
            if (!admission.TryEnterAhead(DiscardStagedAsync))
            {
                gate.Release();
                return;
            }

            staged = (
                plan.MutantId.Value,
                StartAsync(plan.MutantId.Value, launch.MemoryLimitBytes, cancellation)
            );
        }
    }

    /// <summary>
    /// この変異のために先に起動した worker の引き取り
    /// 引き取った側による枠の返却
    /// </summary>
    /// <param name="mutantId">これから走らせる変異の連番</param>
    /// <param name="ready">初期化を始めた worker</param>
    /// <returns>先に起動していれば真</returns>
    private bool TryTakeStaged(int mutantId, [NotNullWhen(true)] out Task<Started>? ready)
    {
        lock (staging)
        {
            ready = staged is { } taken && taken.MutantId == mutantId ? taken.Ready : null;
            if (ready is not null)
                staged = null;
            return ready is not null;
        }
    }

    /// <summary>引き取られなかった worker の停止と枠の返却</summary>
    /// <remarks>
    /// 引き取られないのは取り消しのときと出番の前に別の worker がその枠を要するとき
    /// 止めた計画は順番が来たときに自分の worker を起動
    /// </remarks>
    /// <returns>停止の完了</returns>
    internal async Task DiscardStagedAsync()
    {
        if (!TryUnstage(out var ready))
            return;
        await StopAsync(ready).ConfigureAwait(false);
        admission.Exit();
        gate.Release();
    }

    /// <summary>引き取られなかった worker の停止(待機も枠の返却もなし)</summary>
    private void AbandonStaged()
    {
        if (TryUnstage(out var ready))
            _ = StopAsync(ready);
    }

    /// <summary>先に起動した worker の取り外し</summary>
    private bool TryUnstage([NotNullWhen(true)] out Task<Started>? ready)
    {
        lock (staging)
        {
            ready = staged?.Ready;
            staged = null;
            return ready is not null;
        }
    }

    /// <summary>初期化を終えるのを待っての worker の停止</summary>
    private static async Task StopAsync(Task<Started> ready)
    {
        try
        {
            (await ready.ConfigureAwait(false)).Dispose();
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            // 起動に失敗した worker には止めるものなし
        }
    }

    /// <summary>変異を事前に活性化した新規 worker の起動と初期化</summary>
    /// <param name="mutantId">活性化する変異の連番(対照なら NoMutant)</param>
    /// <param name="memoryBytes">worker に課す常駐メモリの上限(課さなければ不在)</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>初期化の応答を得た worker</returns>
    private async Task<Started> StartAsync(
        int mutantId,
        long? memoryBytes,
        CancellationToken cancellation
    )
    {
        var total = launch.Timing.Clock.GetTimestamp();
        var instruction = InjectionContract.Activation(mutantId);
        var client = await WorkerClient
            .StartAsync(
                launch with
                {
                    MemoryLimitBytes = memoryBytes,
                },
                WorkerRequests.Environment(launch, instruction)
            )
            .ConfigureAwait(false);
        try
        {
            var init = await client
                .SendAsync(
                    WorkerRequests.Init(launch, instruction),
                    TimeSpan.FromMinutes(2),
                    cancellation
                )
                .ConfigureAwait(false);
            return new Started(client, init, total);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>初期化の応答まで得た新規 worker</summary>
    /// <param name="Client">worker との接続</param>
    /// <param name="Init">初期化の応答</param>
    /// <param name="Total">起動からの経過</param>
    private sealed record Started(WorkerClient Client, WorkerExchange Init, long Total)
        : IDisposable
    {
        /// <inheritdoc />
        public void Dispose() => Client.Dispose();
    }
}
