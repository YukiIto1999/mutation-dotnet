using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>worker が指示を受けた記録に基づいて経過と期限切れを再現する時計</summary>
/// <remarks>応答の内容、読み取り、process の停止は本物の通信を通す。台本に待ちがなければ worker の応答が届くまで期限を進めない</remarks>
internal sealed class ScriptedTiming(
    Func<Task<List<WorkerCall>>> journal,
    IReadOnlyDictionary<string, int>? elapsedByRun = null
) : WorkerTiming
{
    private readonly LogicalClock clock = new();

    /// <inheritdoc />
    public override TimeProvider Clock => clock;

    /// <inheritdoc />
    public override async Task<string?> WaitAsync(Task<string?> response, int processId, int sequence, TimeSpan timeout, CancellationToken cancellation)
    {
        if (elapsedByRun is null)
        {
            return await response.WaitAsync(cancellation);
        }

        while (!response.IsCompleted)
        {
            cancellation.ThrowIfCancellationRequested();
            if (await ObservedRunAsync(processId, sequence) is { } key)
            {
                if (elapsedByRun.TryGetValue(key, out var elapsed) && elapsed == ScriptedWorkerRun.NeverAnswers)
                {
                    throw new TimeoutException();
                }
                break;
            }

            await Task.WhenAny(response, Task.Delay(25, cancellation));
        }

        var answer = await response.WaitAsync(cancellation);
        if (await ObservedRunAsync(processId, sequence) is { } completed && elapsedByRun.TryGetValue(completed, out var duration) && duration > 0)
        {
            clock.Advance(duration);
        }
        return answer;
    }

    /// <summary>指示が記録されたら、run の実行形と変異連番で台本に対応づける</summary>
    private async Task<string?> ObservedRunAsync(int processId, int sequence) =>
        (await journal()).Where(call => call.Pid == processId).ElementAtOrDefault(sequence - 1) is
            { Request: WorkerCall.RunRequest, Mode: var mode, MutantId: int id } ? $"{mode}:{id}" : null;

    /// <summary>台本の所要時間だけを加える単調時計</summary>
    private sealed class LogicalClock : TimeProvider
    {
        private long timestamp;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Interlocked.Read(ref timestamp);

        public void Advance(int milliseconds) => Interlocked.Add(ref timestamp, milliseconds);
    }
}
