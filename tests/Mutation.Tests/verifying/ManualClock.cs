using System.Collections.Concurrent;

namespace Mutation.Tests;

/// <summary>待ちの期限を、実時間ではなく検査の指示で来させる時計</summary>
internal sealed class ManualClock : TimeProvider
{
    /// <summary>待ちの長さから、その期限を来させる操作への対応。待ちが始まるまで未完了</summary>
    private readonly ConcurrentDictionary<TimeSpan, TaskCompletionSource<Action>> waits = [];

    /// <inheritdoc />
    public override ITimer CreateTimer(
        TimerCallback callback,
        object? state,
        TimeSpan dueTime,
        TimeSpan period
    )
    {
        Wait(dueTime).TrySetResult(() => callback(state));
        return new PendingTimer();
    }

    /// <summary>この長さの最初の待ちが始まるのを待ち、その期限を来させる</summary>
    /// <param name="dueTime">待ちの長さ</param>
    internal async Task ExpireAsync(TimeSpan dueTime) => (await Wait(dueTime).Task)();

    /// <summary>この長さの待ちが始まったか</summary>
    /// <param name="dueTime">待ちの長さ</param>
    /// <returns>待ちが始まっていれば真</returns>
    internal bool Started(TimeSpan dueTime) =>
        waits.TryGetValue(dueTime, out var wait) && wait.Task.IsCompleted;

    /// <summary>この長さの待ちの記録</summary>
    private TaskCompletionSource<Action> Wait(TimeSpan dueTime) =>
        waits.GetOrAdd(
            dueTime,
            _ => new TaskCompletionSource<Action>(
                TaskCreationOptions.RunContinuationsAsynchronously
            )
        );

    /// <summary>自分からは期限の来ない待ち</summary>
    private sealed class PendingTimer : ITimer
    {
        /// <inheritdoc />
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        /// <inheritdoc />
        public void Dispose()
        {
            // 解放するものを持たない
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
