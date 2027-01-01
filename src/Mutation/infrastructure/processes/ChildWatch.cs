using System.Diagnostics;
using Mutation.Domain;

namespace Mutation.Infrastructure.Processes;

/// <summary>起動した子 process の終わりか上限か取り消しまでの監視と止めると決めたときの停止</summary>
internal static class ChildWatch
{
    /// <summary>停止を求めた専用 group が止まるのを待つ上限</summary>
    /// <remarks>
    /// 監視は停止を求められれば group へ SIGKILL を送るだけなので遅れは機械の負荷で実行の順番が回らない場合に限定
    /// 停止を確認できなければ走行全体の失敗になるため待ち時間の上限を長く設定
    /// </remarks>
    private static readonly TimeSpan StopGrace = TimeSpan.FromMinutes(2);

    /// <summary>終わるか上限を超えるか取り消されるまでの監視</summary>
    /// <param name="process">起動済みの監視 process か直接起動した root</param>
    /// <param name="control">Linux で停止を要求する制御 pipe の書き口</param>
    /// <param name="limits">子を止める上限</param>
    /// <param name="waits">期限を計る時計</param>
    /// <param name="cancellation">走行の取り消し要求</param>
    /// <returns>超えた上限か取り消しか停止確認の失敗のいずれかと常駐メモリの最大</returns>
    public static async Task<(
        Overrun? Overrun,
        bool Cancelled,
        bool StopUnconfirmed,
        long? PeakBytes
    )> WaitAsync(
        Process process,
        StreamWriter? control,
        RunLimits limits,
        TimeProvider waits,
        CancellationToken cancellation
    )
    {
        using var deadline = new CancellationTokenSource(limits.Timeout, waits);
        using var excess = new CancellationTokenSource();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(
            deadline.Token,
            excess.Token,
            cancellation
        );
        using var sampling = new HostSampling(
            () => process.HasExited ? null : HostMemory.TreePeakBytes(process.Id),
            limits.MemoryBytes,
            () => _ = excess.CancelAsync()
        );
        try
        {
            await process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
            return (null, false, false, sampling.MeasurePeak());
        }
        catch (OperationCanceledException)
        {
            Overrun? overrun = (cancellation.IsCancellationRequested, sampling.Exceeded) switch
            {
                (true, _) => null,
                (_, { } limitBytes) => new Overrun.Memory(limitBytes),
                _ => new Overrun.Deadline(),
            };
            var peakBytes = sampling.MeasurePeak();
            if (control is null)
            {
                Kill(process);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            else if (
                !await LinuxChildProcess
                    .StopAsync(process, control, StopGrace)
                    .ConfigureAwait(false)
            )
            {
                return (null, false, true, peakBytes);
            }

            return (overrun, overrun is null, false, peakBytes);
        }
    }

    /// <summary>
    /// 子孫ごとの停止
    /// 期限と同時に終わった process には殺す対象なし
    /// </summary>
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // 既に終わっている状態
        }
    }
}
