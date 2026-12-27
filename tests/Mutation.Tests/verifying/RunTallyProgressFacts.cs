using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>判定の確定の進捗を、間引いても最後の一件まで伝えるかの検査</summary>
public sealed class RunTallyProgressFacts
{
    /// <summary>二十分の一ごとに間引いた進捗が、件数が割り切れなくても全件の確定で終わること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Thinned_progress_still_reports_the_last_verdict()
    {
        const int total = 41;
        var reported = new List<RunProgress.VerdictProgress>();
        var tally = new RunTally(
            total,
            update => reported.Add((RunProgress.VerdictProgress)update),
            (_, _) => { }
        );

        for (var i = 0; i < total; i++)
        {
            var plan = new MutantPlan(
                new MutantId(i),
                new MutantExecution.Isolated([new(0)], 1_000)
            );
            tally.Record(plan, new MutantVerdict.Survived(), 1, 1, isolated: true, null);
        }

        await Assert
            .That(reported.Select(update => update.Done))
            .IsEquivalentTo(
                Enumerable.Range(1, total / 2).Select(step => step * 2).Append(total),
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
        await Assert.That(reported.All(update => update.Total == total)).IsTrue();
    }
}
