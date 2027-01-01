using System.Collections.Concurrent;
using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>process 木の常駐メモリを定期的に測定するときに最大と上限の超過を取り違えず破棄の後に何も止めないことの検査</summary>
public sealed class HostSamplingFacts
{
    private const long Limit = 100;

    /// <summary>上限を超えた測定で一度だけ通知して超えた上限を答えその後に減っても取り消さないこと</summary>
    [Test]
    public async Task Exceeding_the_limit_is_reported_once_and_stays_reported()
    {
        var resident = Limit + 1;
        var notified = 0;
        var exceeded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sampling = new HostSampling(
            () => Volatile.Read(ref resident),
            Limit,
            () =>
            {
                Interlocked.Increment(ref notified);
                exceeded.TrySetResult();
            }
        );

        await exceeded.Task.WaitAsync(Patience.Limit);
        await Assert.That(sampling.Exceeded).IsEqualTo(Limit);
        Volatile.Write(ref resident, 1);

        await Assert.That(sampling.MeasurePeak()).IsEqualTo(Limit + 1);
        await Assert.That(sampling.Exceeded).IsEqualTo(Limit);
        await Assert.That(Volatile.Read(ref notified)).IsEqualTo(1);
    }

    /// <summary>上限ちょうどまで使う process と上限を課さない process は測り続けても止めないこと</summary>
    /// <param name="limitBytes">課す上限(課さなければ不在)</param>
    [Test]
    [Arguments(Limit)]
    [Arguments(null)]
    public async Task A_process_within_the_limit_is_measured_without_being_stopped(long? limitBytes)
    {
        const int rounds = 3;
        var measured = 0;
        var notified = 0;
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sampling = new HostSampling(
            () =>
            {
                if (Interlocked.Increment(ref measured) > rounds)
                    settled.TrySetResult();
                return Limit;
            },
            limitBytes,
            () => Interlocked.Increment(ref notified)
        );

        await settled.Task.WaitAsync(Patience.Limit);

        await Assert.That(sampling.Exceeded).IsNull();
        await Assert.That(sampling.MeasurePeak()).IsEqualTo(Limit);
        await Assert.That(Volatile.Read(ref notified)).IsEqualTo(0);
    }

    /// <summary>最大は後から測れなくなっても小さくなっても保ち一度も測れなければ 0 でなく不在にすること</summary>
    [Test]
    public async Task The_peak_survives_later_readings_and_is_absent_without_any()
    {
        var readings = new ConcurrentQueue<long?>([null, 40, 70, null]);
        using var sampling = new HostSampling(
            () => readings.TryDequeue(out var next) ? next : 10,
            null,
            () => { }
        );
        while (!readings.IsEmpty)
        {
            sampling.MeasurePeak();
        }
        using var blind = new HostSampling(() => null, Limit, () => { });

        await Assert.That(sampling.MeasurePeak()).IsEqualTo(70);
        await Assert.That(blind.MeasurePeak()).IsNull();
        await Assert.That(blind.Exceeded).IsNull();
    }

    /// <summary>
    /// 破棄は進行中の測定と通知を待ってから戻りその後は process を測らず通知もしないこと
    /// 止める先の番号が別の process のものになる可能性
    /// </summary>
    [Test]
    public async Task Disposal_waits_for_the_running_measurement_and_ends_all_notifications()
    {
        var order = new ConcurrentQueue<string>();
        using var measuring = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var sampling = new HostSampling(
            () =>
            {
                order.Enqueue("measured");
                measuring.Set();
                release.Wait(Patience.Limit);
                return Limit + 1;
            },
            Limit,
            () => order.Enqueue("notified")
        );
        await Assert.That(measuring.Wait(Patience.Limit)).IsTrue();

        var disposal = Task.Run(() =>
        {
            sampling.Dispose();
            order.Enqueue("disposed");
        });
        release.Set();
        await disposal.WaitAsync(Patience.Limit);

        await Assert.That(order.Last()).IsEqualTo("disposed");
        await Assert.That(sampling.MeasurePeak()).IsEqualTo(Limit + 1);
        await Assert.That(string.Join(',', order)).IsEqualTo("measured,notified,disposed");
    }
}
