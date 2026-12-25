namespace Mutation.Infrastructure.Workers;

public sealed partial class WorkerClient
{
    /// <summary>要求の pipe を閉じてから worker が自分で終わるのを待つ上限。過ぎたら殺す</summary>
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(5);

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
        responseReader.Dispose();
        requestPipe.Dispose();
        responsePipe.Dispose();
        process.Dispose();
    }

    /// <summary>worker の停止と要求の書き込み口の解放</summary>
    /// <remarks>
    /// SIGKILL で止めた worker では、テストのコードが ProcessExit などに置いた後始末が走らない。
    /// 子 process を持たない worker は要求の pipe の EOF で自分で終わらせ、猶予のうちに終わらなければ殺す。
    /// 子 process を持つか数えられない worker は、子孫を残さないよう木ごと殺す。
    /// 殺した worker も終わるまで待ち、呼び手が消す directory へ書いている途中にしない
    /// </remarks>
    private void Stop()
    {
        var selfExit = !process.HasExited && HasChildren(process.Id) is false;
        if (!selfExit)
        {
            Kill();
        }

        try
        {
            requestWriter.Dispose();
        }
        catch (IOException)
        {
            // 停止した worker の pipe は判定の根拠にならないため閉じる際の切断は無害
        }

        if (!process.WaitForExit(ExitGrace) && selfExit)
        {
            Kill();
            _ = process.WaitForExit(ExitGrace);
        }
    }

    /// <summary>process が子 process を持つか。/proc で数えられない環境では不在</summary>
    private static bool? HasChildren(int processId)
    {
        try
        {
            return Directory.EnumerateDirectories($"/proc/{processId}/task")
                .Any(task => File.ReadAllText(Path.Join(task, "children")).Length > 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
