using Mutation.Infrastructure.Workers;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>入場の判定と host の必要量を、同時に触れる相手がいるときにも正しく保つかの検査</summary>
public sealed class AdmissionContentionFacts
{
    /// <summary>取り消し済みで入場を求めると入場せず、枠を数えないので、後の入場が一つ目として認められること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_cancelled_entrant_is_not_admitted_and_takes_no_slot()
    {
        using var admission = new MemoryAdmission(() => 1L << 40);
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
            release.Wait(Patience.Limit);
            return 1L << 40;
        });

        var first = Task.Run(() => admission.EnterAsync(CancellationToken.None));
        await Assert.That(measuring.Wait(Patience.Limit)).IsTrue();
        var refused = admission.TryEnter();
        release.Set();

        await Assert.That(refused).IsFalse();
        await Assert.That(await first.WaitAsync(Patience.Limit)).IsTrue();
        await Assert.That(admission.TryEnter()).IsFalse();
    }

    /// <summary>多数の host の実測が同時に必要量を引き上げても、止まらずに全ての値の最大に落ち着くこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Concurrent_raises_settle_on_the_largest_value()
    {
        const int writers = 8;
        const int perWriter = 50_000;
        using var admission = new MemoryAdmission(() => null);

        await Task.Run(() => Parallel.For(0, writers, new ParallelOptions { MaxDegreeOfParallelism = writers }, writer =>
        {
            for (var i = 1; i <= perWriter; i++)
            {
                admission.Ran(((long)i * writers) + writer);
            }
        })).WaitAsync(Patience.Limit);

        await Assert.That(admission.HostPeakBytes).IsEqualTo(((long)perWriter * writers) + writers - 1);
    }
}
