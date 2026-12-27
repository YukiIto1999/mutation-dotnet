using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>別の実行に引き継いだ変異の、確定した判定の取り下げの検査</summary>
public sealed class RunTallyWithdrawFacts
{
    /// <summary>確定した判定の取り下げを未判定として伝え、確定した件数から引き、次の記録に費やした分を足すこと</summary>
    [Test]
    public async Task Withdrawing_a_settled_verdict_is_announced_and_uncounted()
    {
        List<(MutantId, MutantVerdict)> settled = [];
        List<int> reported = [];
        var tally = new RunTally(
            2,
            Into(reported),
            (mutant, verdict) => settled.Add((mutant, verdict))
        );
        tally.Record(Plan(1), new MutantVerdict.Survived(), 1, 10, isolated: false, null);

        tally.Withdraw(Plan(1), elapsedMs: 10, executedTests: 1);

        await Assert.That(tally.Result().Verdicts).IsEmpty();
        await Assert.That(tally.Result().Timings).IsEmpty();

        tally.Record(Plan(2), new MutantVerdict.Survived(), 1, 10, isolated: false, null);
        await Assert.That(reported).IsEquivalentTo([1]);

        tally.Record(Plan(1), new MutantVerdict.Killed("W.A"), 3, 30, isolated: true, null);
        await Assert.That(reported).IsEquivalentTo([1, 2], CollectionOrdering.Matching);
        await Assert
            .That(settled)
            .IsEquivalentTo(
                [
                    (new MutantId(1), new MutantVerdict.Survived()),
                    (new MutantId(1), new MutantVerdict.Unjudged(new UnjudgedCause.NotRun())),
                    (new MutantId(2), new MutantVerdict.Survived()),
                    (new MutantId(1), (MutantVerdict)new MutantVerdict.Killed("W.A")),
                ],
                CollectionOrdering.Matching
            );
        await Assert
            .That(tally.Result().Timings.Single(timing => timing.MutantId == new MutantId(1)))
            .IsEqualTo(new MutantTiming(new MutantId(1), 40, 4, true));
    }

    /// <summary>確定していない変異の引き継ぎでは、取り下げを伝えず、件数も変えないこと</summary>
    [Test]
    public async Task Handing_over_an_unsettled_mutant_is_not_announced()
    {
        List<MutantId> settled = [];
        List<int> reported = [];
        var tally = new RunTally(1, Into(reported), (mutant, _) => settled.Add(mutant));

        tally.Withdraw(Plan(1), elapsedMs: 10, executedTests: 1);
        await Assert.That(settled).IsEmpty();

        tally.Record(Plan(1), new MutantVerdict.Survived(), 1, 10, isolated: true, null);
        await Assert.That(reported).IsEquivalentTo([1]);
    }

    /// <summary>伝えられた確定の件数を書き足す通知先</summary>
    private static Action<RunProgress> Into(List<int> reported) =>
        progress => reported.Add(((RunProgress.VerdictProgress)progress).Done);

    /// <summary>一件のテストの隔離の計画</summary>
    private static MutantPlan Plan(int mutantId) =>
        new(new MutantId(mutantId), new MutantExecution.Isolated([new(0)], 1_000));
}
