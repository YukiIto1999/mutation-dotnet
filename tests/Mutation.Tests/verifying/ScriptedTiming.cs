using System.Collections.Concurrent;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>worker が指示を受けた記録に基づいて経過と期限切れを再現する時計</summary>
/// <remarks>
/// 応答の内容、読み取り、process の停止は本物の通信を通す。台本に待ちがなければ worker の応答が届くまで期限を進めない
/// 所要時間は回数を付けたキーを先に引き、無ければ回数のないキーを引く。測り直す前の待ちは記録だけして待たない
/// </remarks>
internal sealed class ScriptedTiming(
    Func<Task<List<WorkerCall>>> journal,
    IReadOnlyDictionary<string, int>? elapsedByRun = null
) : WorkerTiming
{
    private readonly LogicalClock clock = new();

    /// <inheritdoc />
    public override TimeProvider Clock => clock;

    /// <summary>測り直す前に求められた待ちの記録</summary>
    public ConcurrentQueue<TimeSpan> Pauses { get; } = new();

    /// <inheritdoc />
    public override Task<bool> PauseAsync(TimeSpan delay, CancellationToken cancellation)
    {
        Pauses.Enqueue(delay);
        return Task.FromResult(true);
    }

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
                if (Elapsed(key) == ScriptedWorkerRun.NeverAnswers)
                {
                    throw new TimeoutException();
                }
                break;
            }

            await Task.WhenAny(response, Task.Delay(25, cancellation));
        }

        var answer = await response.WaitAsync(cancellation);
        if (await ObservedRunAsync(processId, sequence) is { } completed && Elapsed(completed) is > 0 and var duration)
        {
            clock.Advance(duration);
        }
        return answer;
    }

    /// <summary>回数を付けたキーを先に引いた台本の所要時間。どちらも無ければ 0</summary>
    private int Elapsed((string Key, int Occurrence) run) =>
        elapsedByRun!.TryGetValue(ScriptedWorkerRun.Nth(run.Key, run.Occurrence), out var nth) ? nth
        : elapsedByRun.GetValueOrDefault(run.Key);

    /// <summary>指示が記録されたら、run の実行形と変異連番と、同じ組の run のうち何回目かで台本に対応づける</summary>
    private async Task<(string Key, int Occurrence)?> ObservedRunAsync(int processId, int sequence)
    {
        var calls = await journal();
        if (calls.Where(call => call.Pid == processId).ElementAtOrDefault(sequence - 1) is not
            { Request: WorkerCall.RunRequest, Mode: var mode, MutantId: int id } observed)
        {
            return null;
        }

        var occurrence = calls.TakeWhile(call => !ReferenceEquals(call, observed))
            .Count(call => call is { Request: WorkerCall.RunRequest } && call.Mode == mode && call.MutantId == id) + 1;
        return ($"{mode}:{id}", occurrence);
    }

    /// <summary>台本の所要時間だけを加える単調時計</summary>
    private sealed class LogicalClock : TimeProvider
    {
        private long timestamp;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Interlocked.Read(ref timestamp);

        public void Advance(int milliseconds) => Interlocked.Add(ref timestamp, milliseconds);
    }
}
