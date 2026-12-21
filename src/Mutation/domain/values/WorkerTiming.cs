namespace Mutation.Domain;

/// <summary>worker 応答の期限と隔離実行の所要時間を測る境界</summary>
internal class WorkerTiming
{
    /// <summary>実時間で期限と所要時間を測る設定</summary>
    public static WorkerTiming System { get; } = new();

    /// <summary>隔離実行の経過を測る単調時計</summary>
    public virtual TimeProvider Clock => TimeProvider.System;

    /// <summary>指定の交換の応答を期限まで待つ</summary>
    /// <param name="response">受信した応答の一行。接続が閉じたら不在</param>
    /// <param name="processId">要求を送った worker の process ID</param>
    /// <param name="sequence">その worker に送った要求の連番</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>期限に間に合った応答</returns>
    public virtual Task<string?> WaitAsync(Task<string?> response, int processId, int sequence, TimeSpan timeout, CancellationToken cancellation) =>
        response.WaitAsync(timeout, cancellation);

    /// <summary>対照の実行を測り直す前の待ち</summary>
    /// <param name="delay">待つ長さ</param>
    /// <param name="cancellation">取り消しの要求。受けたら待ちを抜ける</param>
    /// <returns>待ち終えたら真、取り消しで抜けたら偽</returns>
    public virtual async Task<bool> PauseAsync(TimeSpan delay, CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(delay, cancellation).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
