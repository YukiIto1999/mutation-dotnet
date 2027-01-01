using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

public sealed partial class WorkerClient
{
    /// <summary>資源を解放したか</summary>
    private bool disposed;

    /// <summary>process の即時停止</summary>
    public void Kill()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // HasExited と Kill の間で process が自然終了する競合は無害
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Stop();
        // 自分で終わる worker は終わるまで見張りの対象(終わるまでテストのコードを動かし得るため)
        sampling.Dispose();
        channel.Dispose();
        process.Dispose();
    }

    /// <summary>worker の停止</summary>
    /// <remarks>
    /// SIGKILL で止めた worker ではテストのコードが ProcessExit などに置いた後始末は未実行
    /// 子 process を持たない worker に要求の終端で自分で終わる猶予を与えその間に終わらなければ殺す手順
    /// 子 process を持つか子を数えられない worker は子孫を残さないよう木ごと殺す対象
    /// 接続の前の worker はテストのコードを動かしていないのでそのまま殺す対象
    /// 殺した worker についても終了まで待機(呼び手が directory を消すときに書き込みの途中でないようにするため)
    /// </remarks>
    private void Stop()
    {
        var selfExit = channel.Connected && !process.HasExited && HasChildren(process.Id) is false;
        if (!selfExit)
        {
            Kill();
        }

        channel.CloseRequests();
        if (!process.WaitForExit(timing.ExitGrace) && selfExit)
        {
            Kill();
            _ = process.WaitForExit(timing.ExitGrace);
        }
    }

    /// <summary>接続を閉じた worker の終了を短い上限まで待つ処理</summary>
    /// <remarks>
    /// 接続の終端は process の消滅と同時に到着
    /// 終了の通知はその後に届くことがありすぐに見ると終了前と区別不能
    /// 上限を過ぎても終了していなければ終了の観測が無いまま続行
    /// </remarks>
    private async Task AwaitExitNoticeAsync()
    {
        try
        {
            await exited.Task.WaitAsync(timing.ExitNotice).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // HasExited が偽のままであることは終了を観測できなかったことのしるし
        }
    }

    /// <summary>応答を得られなかった worker の停止</summary>
    /// <param name="error">応答の待機の失敗</param>
    /// <param name="cancelled">呼び出し側が取り消したか</param>
    /// <returns>
    /// 証跡に書く停止の理由と超えた上限
    /// 常駐メモリの上限の見張りが先に止めていれば期限ではなくその上限
    /// </returns>
    private async Task<(string Reason, Overrun? Overrun)> StopAsync(Exception error, bool cancelled)
    {
        if (!cancelled && error is IOException)
        {
            await AwaitExitNoticeAsync().ConfigureAwait(false);
        }

        Kill();
        return (cancelled, sampling.Exceeded, error) switch
        {
            (true, _, _) => ("cancelled", null),
            (_, { } limit, _) => Exceeded(limit),
            (_, _, TimeoutException) => ("deadline", new Overrun.Deadline()),
            _ => ("broken-pipe", null),
        };
    }

    /// <summary>常駐メモリの上限の見張りが worker を止めたことを示す停止の理由</summary>
    private static (string Reason, Overrun Overrun) Exceeded(long limitBytes) =>
        ("memory", new Overrun.Memory(limitBytes));

    /// <summary>process が子 process を持つかどうかの判定結果(/proc で数えられない環境では不在)</summary>
    private static bool? HasChildren(int processId)
    {
        try
        {
            return Directory
                .EnumerateDirectories($"/proc/{processId}/task")
                .Any(task => File.ReadAllText(Path.Join(task, "children")).Length > 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
