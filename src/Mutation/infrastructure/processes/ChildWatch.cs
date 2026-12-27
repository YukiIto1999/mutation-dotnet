using System.Diagnostics;
using Mutation.Domain;

namespace Mutation.Infrastructure.Processes;

/// <summary>起動した子 process の、終わりか上限か取り消しまでの監視と、止めると決めたときの停止</summary>
internal static class ChildWatch
{
    /// <summary>停止を求めた専用 group が止まるのを待つ上限</summary>
    /// <remarks>監視は停止を求められれば group へ SIGKILL を送るだけなので、遅れるのは機械の負荷で実行の順番が回らないときに限る。確認できなければ走行全体の失敗になるので長く取る</remarks>
    private static readonly TimeSpan StopGrace = TimeSpan.FromMinutes(2);

    /// <summary>終わるか、上限を超えるか、取り消されるまでの監視</summary>
    /// <param name="process">起動済みの監視 process か直接起動した root</param>
    /// <param name="control">Linux で停止を要求する制御 pipe の書き口</param>
    /// <param name="limits">子を止める上限</param>
    /// <param name="waits">期限を計る時計</param>
    /// <param name="cancellation">走行の取り消し要求</param>
    /// <returns>超えた上限か、取り消しか、停止確認の失敗と、常駐メモリの最大</returns>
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

    /// <summary>子孫ごとの停止。期限と同時に終わった process は殺す対象が無い</summary>
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // 既に終わっている
        }
    }
}
