using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>進行を伝える間引きの検査</summary>
public sealed class ProgressCadenceFacts
{
    /// <summary>短い間は総数の 20 分の 1 進むまで伝えず、1 分経てば一件の進みでも伝え、その時刻から測り直すこと</summary>
    [Test]
    public async Task A_minute_without_a_report_lets_the_smallest_step_through()
    {
        var clock = new ScriptedTiming.LogicalClock();
        var cadence = new ProgressCadence(1000, clock);
        List<int> told = [];

        void Reach(int done)
        {
            if (cadence.Due(done))
            {
                told.Add(done);
            }
        }

        Reach(49);
        Reach(50);
        clock.Advance(59_999);
        Reach(51);
        clock.Advance(1);
        Reach(52);
        Reach(53);
        Reach(102);

        await Assert
            .That(told)
            .IsEquivalentTo([50, 52, 102], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>時間が経っても、進みが無いか前に伝えた値より減っていれば伝えないこと</summary>
    [Test]
    public async Task A_count_that_did_not_grow_is_never_told()
    {
        var clock = new ScriptedTiming.LogicalClock();
        var cadence = new ProgressCadence(3, clock);

        await Assert.That(cadence.Due(2)).IsTrue();
        clock.Advance(120_000);
        await Assert.That(cadence.Due(2)).IsFalse();
        await Assert.That(cadence.Due(1)).IsFalse();
        await Assert.That(cadence.Due(3)).IsTrue();
        await Assert.That(cadence.Due(3)).IsFalse();
    }
}
