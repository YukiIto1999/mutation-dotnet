using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.WorkerClientFacts;

namespace Mutation.Tests;

/// <summary>worker に課した常駐メモリの上限が、終わりかけの worker を止め、上限の前に得た応答を残すことの検査</summary>
/// <remarks>台本の worker を本物の WorkerClient で起動し、TMPDIR を検査ごとの directory へ向ける</remarks>
public sealed class WorkerClientMemoryLimitFacts
{
    /// <summary>自分で終わるのを待つ間に際限なく確保し始めた worker も、猶予を使い切る前に上限で止めること</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_that_outgrows_its_memory_limit_while_it_exits_is_stopped()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const long limit = 100;
        using var fixture = new Fixture();
        // 読み手のいない FIFO への書き込みが、終わりかけの worker を引き留める
        using (var fifo = Process.Start("/bin/sh", ["-c", "mkfifo \"$0\"", fixture.ExitMarker]))
        {
            await fifo.WaitForExitAsync();
        }
        var timing = new ExitWatch();
        var client = await fixture.StartAsync(
            fixture.ExitMarker,
            configure: launch =>
                launch with
                {
                    Timing = timing,
                    MemoryLimitBytes = limit,
                    Footprint = _ => timing.Waits > 0 ? limit + 1 : 1,
                }
        );
        await Fixture.OpenAsync(client);

        client.Dispose();

        await Assert.That(timing.Waits).IsEqualTo(1);
    }

    /// <summary>応答を書き終えた後に常駐メモリの上限を超えて止めた worker の応答は、上限の超過に置き換えずに採ること</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task An_answer_given_before_the_memory_limit_was_exceeded_is_kept()
    {
        const long limit = 100;
        using var fixture = new Fixture();
        var timing = new OutgrownAfterAnswer();
        using var client = await fixture.StartAsync(configure: launch =>
            launch with
            {
                Timing = timing,
                MemoryLimitBytes = limit,
                Footprint = _ => timing.Answered ? limit + 1 : 1,
            }
        );

        var exchange = await client.SendAsync(Fixture.Init, Patience.Limit);

        await Assert.That(client.HasExited).IsTrue();
        await Assert.That(exchange.Response).IsTypeOf<WorkerResponse.Opened>();
        await Assert.That(exchange.Overrun).IsNull();
    }

    /// <summary>worker が自分で終わるのを待ち始めた回数を数える時計。猶予を使い切って殺した後にも待つので、そのときは 2 になる</summary>
    private sealed class ExitWatch : WorkerTiming
    {
        private int waits;

        /// <summary>終わるのを待ち始めた回数</summary>
        public int Waits => Volatile.Read(ref waits);

        /// <inheritdoc />
        public override TimeSpan ExitGrace
        {
            get
            {
                Interlocked.Increment(ref waits);
                return Patience.Limit;
            }
        }
    }

    /// <summary>応答を受けた後、上限の見張りが worker を止め終えるまで、応答を渡さない時計</summary>
    private sealed class OutgrownAfterAnswer : WorkerTiming
    {
        private volatile bool answered;

        /// <summary>worker の応答を受けたか</summary>
        public bool Answered => answered;

        /// <inheritdoc />
        public override async Task<string?> WaitAsync(
            Task<string?> response,
            int processId,
            int sequence,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            var line = await response.WaitAsync(timeout, cancellation);
            using var worker = Process.GetProcessById(processId);
            answered = true;
            await worker.WaitForExitAsync(cancellation).WaitAsync(timeout, cancellation);
            return line;
        }
    }
}
