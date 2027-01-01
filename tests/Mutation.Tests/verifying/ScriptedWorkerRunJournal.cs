using System.Diagnostics;

namespace Mutation.Tests;

/// <summary>worker 群が残した受信記録の読み込みとその記録に基づく取り消しと process の残存の観測</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>Mutation.ScriptedWorker と共有する受信記録の file 名</summary>
    private const string JournalFileName = "journal.log";

    /// <summary>process の消滅を見る間隔</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(25);

    /// <summary>worker 群が残した記録の読み込み</summary>
    /// <returns>受信順の worker 指示の記録</returns>
    private async Task<List<WorkerCall>> ReadJournalAsync()
    {
        var path = Path.Combine(directory, JournalFileName);
        if (!File.Exists(path))
        {
            return [];
        }

        var lines = await File.ReadAllLinesAsync(path);
        return lines.Select(WorkerCall.Parse).ToList();
    }

    /// <summary>init を受けた worker の数</summary>
    /// <returns>記録にある process のうち開くよう指示されたものの数</returns>
    public async Task<int> OpenedAsync() =>
        (await ReadJournalAsync()).Count(call => call.Request == WorkerCall.InitRequest);

    /// <summary>worker が受けた指示が条件に至るまで待ってからの取り消し</summary>
    /// <param name="cancellation">取り消しを発する元</param>
    /// <param name="reached">受信した指示の記録から取り消す時点に至ったかを決める条件</param>
    /// <returns>取り消しを発したことを表す task</returns>
    /// <exception cref="TimeoutException">条件に至らないまま待ちの上限を過ぎた状態</exception>
    private async Task CancelWhenAsync(
        CancellationTokenSource cancellation,
        Func<IReadOnlyList<WorkerCall>, bool> reached
    )
    {
        var waited = Stopwatch.StartNew();
        while (!reached(await ReadJournalAsync()))
        {
            if (waited.Elapsed > Patience.Limit)
            {
                await cancellation.CancelAsync();
                throw new TimeoutException("worker が条件の指示を受けなかった");
            }

            await Task.Delay(PollInterval, CancellationToken.None);
        }

        await cancellation.CancelAsync();
    }

    /// <summary>待ちの上限を過ぎても存続する worker の特定</summary>
    /// <param name="calls">終了を確かめる worker が受けた指示の記録</param>
    /// <returns>待ちの上限を過ぎても存続する process id の列</returns>
    private static async Task<List<int>> StillRunningAsync(List<WorkerCall> calls)
    {
        var running = calls.Select(call => call.Pid).Distinct().Where(IsRunning).ToList();
        var waited = Stopwatch.StartNew();
        while (running.Count > 0 && waited.Elapsed < Patience.Limit)
        {
            await Task.Delay(PollInterval);
            running = running.Where(IsRunning).ToList();
        }

        return running;
    }

    /// <summary>worker process の残存の判定</summary>
    /// <param name="pid">状態を確かめる process の id</param>
    /// <returns>実行中なら真</returns>
    internal static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
