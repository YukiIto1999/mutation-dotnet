using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Assertions.Enums;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>作り直した worker でたどり直すときに省く位置の決め方の検査</summary>
public sealed class WalkReplayFacts
{
    /// <summary>状態を何も変えないと最後に確かめた位置だけを省くこと</summary>
    [Test]
    public async Task Only_positions_last_seen_without_any_change_are_skipped()
    {
        var replay = new WalkReplay();
        foreach (var position in Enumerable.Range(0, 3))
        {
            replay.Learn(position, Stepped(WorkerContract.OutcomeSurvived));
        }

        await Assert.That(replay.Before(4)).IsEquivalentTo([3]);

        replay.Learn(0, Stepped(WorkerContract.OutcomeSurvived, changes: "Target:Registry.Items"));
        replay.Learn(
            1,
            Stepped(WorkerContract.OutcomeSurvived, libraryChanges: "Library:Pool.Items")
        );

        await Assert.That(replay.Before(4)).IsEquivalentTo([0, 1, 3], CollectionOrdering.Matching);
    }

    /// <summary>位置を省いた worker が失敗したときだけ以後は位置を省かないたどり直しに切り替えること</summary>
    [Test]
    public async Task Skipping_stops_only_after_a_worker_that_skipped_fails()
    {
        var replay = new WalkReplay();
        replay.Learn(1, Stepped(WorkerContract.OutcomeSurvived));
        await Assert.That(replay.Before(1)).IsEquivalentTo([0]);
        await Assert.That(replay.Distrust()).IsFalse();
        await Assert.That(replay.Abridges).IsTrue();

        await Assert.That(replay.Before(2)).IsEquivalentTo([0]);
        await Assert.That(replay.Distrust()).IsTrue();
        await Assert.That(replay.Abridges).IsFalse();
        await Assert.That(replay.Before(2)).IsEquivalentTo([0, 1], CollectionOrdering.Matching);
    }
}
