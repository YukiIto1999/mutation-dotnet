using Mutation.Infrastructure.Workers;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>入場の判定と常駐メモリの最大を、同時に触れる相手がいるときにも正しく保つかの検査</summary>
public sealed class AdmissionContentionFacts
{
    /// <summary>応答を待つ上限。正しければ即座に終わる</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>取り消し済みで入場を求めると入場せず、枠を数えないので、後の入場が一つ目として認められること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_cancelled_entrant_is_not_admitted_and_takes_no_slot()
    {
        using var admission = new MemoryAdmission(() => 1L << 40, _ => null);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.That(await admission.EnterAsync(cancelled.Token)).IsFalse();
        await Assert.That(admission.TryEnter()).IsTrue();
        await Assert.That(admission.TryEnter()).IsFalse();
    }

    /// <summary>別の入場が判定の途中にある間は、待たない入場を認めないこと</summary>
    /// <remarks>使えるメモリの測定を止めて、先の入場を判定の途中に留める</remarks>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Waitless_entry_is_refused_while_another_entrant_is_being_judged()
    {
        using var measuring = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var admission = new MemoryAdmission(() =>
        {
            measuring.Set();
            release.Wait(Patience);
            return 1L << 40;
        }, _ => null);

        var first = Task.Run(() => admission.EnterAsync(CancellationToken.None));
        await Assert.That(measuring.Wait(Patience)).IsTrue();
        var refused = admission.TryEnter();
        release.Set();

        await Assert.That(refused).IsFalse();
        await Assert.That(await first.WaitAsync(Patience)).IsTrue();
        await Assert.That(admission.TryEnter()).IsFalse();
    }

    /// <summary>多数の測定が同時に最大を引き上げても、止まらずに全ての値の最大に落ち着くこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Concurrent_raises_settle_on_the_largest_value()
    {
        const int writers = 8;
        const int perWriter = 50_000;
        var peak = 0L;

        await Task.Run(() => Parallel.For(0, writers, new ParallelOptions { MaxDegreeOfParallelism = writers }, writer =>
        {
            for (var i = 1; i <= perWriter; i++)
            {
                HostSampling.Raise(ref peak, ((long)i * writers) + writer);
            }
        })).WaitAsync(Patience);

        await Assert.That(Interlocked.Read(ref peak)).IsEqualTo(((long)perWriter * writers) + writers - 1);
    }
}
