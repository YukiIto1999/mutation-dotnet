using Mutation.Domain;
using static Mutation.Tests.InheritingTarget;

namespace Mutation.Tests;

/// <summary>strict の照合が食い違い、取り下げられ、取り消されたときに、判定の記録と保存に残す判定の検査</summary>
public sealed class InheritanceAuditRecordFacts
{
    /// <summary>標本の食い違いを見つけた時点で、照合の終わりを待たずに、実行で確かめた判定だけの記録に置き換え、その後の判定をそこへ追記すること</summary>
    /// <remarks>照合の途中で走行が止まっても、否定された前回の判定が記録に残らない</remarks>
    [Test]
    public async Task A_refuted_sample_drops_the_inherited_verdicts_before_the_audit_ends()
    {
        var pipeline = Inheriting(30, new MutantVerdict.Survived());
        pipeline.OnControlled = (plans, control) =>
        {
            control.Settled(plans[0].MutantId, new MutantVerdict.Survived());
            control.Settled(plans[1].MutantId, new MutantVerdict.Killed("fresh"));
            control.Settled(plans[2].MutantId, new MutantVerdict.Survived());
            throw new InvalidOperationException("worker host died");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await pipeline.JudgeAsync(Strict, withBaseline: true)
        );

        var sample = pipeline.Executed.Single().Select(plan => plan.MutantId).ToArray();
        await Assert.That(pipeline.Begun.Count).IsEqualTo(2);
        await Assert
            .That(
                pipeline
                    .Begun[0]
                    .Verdicts.Values.Count(verdict => verdict is MutantVerdict.Survived)
            )
            .IsEqualTo(30);
        await Assert
            .That(
                pipeline
                    .Begun[1]
                    .Verdicts.Where(pair => pair.Value is not MutantVerdict.Unjudged)
                    .ToDictionary()
            )
            .IsEquivalentTo(
                new Dictionary<MutantId, MutantVerdict>
                {
                    [sample[0]] = new MutantVerdict.Survived(),
                    [sample[1]] = new MutantVerdict.Killed("fresh"),
                }
            );
        await Assert
            .That(pipeline.Appended.Select(entry => entry.Id))
            .IsEquivalentTo([sample[0], sample[2]]);
    }

    /// <summary>標本の判定が取り下げられれば、記録を継承した判定に戻すこと</summary>
    [Test]
    public async Task A_withdrawn_sample_goes_back_to_its_inherited_verdict_in_the_journal()
    {
        var pipeline = Inheriting(10, new MutantVerdict.Killed("earlier"));
        pipeline.OnControlled = (plans, control) =>
        {
            control.Settled(plans[0].MutantId, new MutantVerdict.Killed("fresh"));
            control.Settled(
                plans[0].MutantId,
                new MutantVerdict.Unjudged(new UnjudgedCause.NotRun())
            );
            throw new InvalidOperationException("worker host died");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await pipeline.JudgeAsync(Strict, withBaseline: true)
        );

        await Assert
            .That(pipeline.Appended.Select(entry => entry.Verdict).ToArray())
            .IsEquivalentTo(
                new MutantVerdict[]
                {
                    new MutantVerdict.Killed("fresh"),
                    new MutantVerdict.Killed("earlier"),
                },
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
        await Assert.That(pipeline.Begun.Count).IsEqualTo(1);
    }

    /// <summary>照合の途中で取り消された走行は、標本を未判定のまま報告し、継承した判定は標本の分も次の走行のために保存すること</summary>
    [Test]
    public async Task A_cancelled_audit_reports_the_sample_as_unjudged_and_saves_every_inherited_verdict()
    {
        using var cancellation = new CancellationTokenSource();
        var pipeline = Inheriting(
            10,
            new MutantVerdict.Killed("earlier"),
            plans =>
            {
                cancellation.Cancel();
                return FakePipeline.Verdicts(
                    plans,
                    _ => new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted())
                );
            }
        );
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(
            Strict,
            withBaseline: true,
            progress,
            cancellation.Token
        );

        await Assert.That(pipeline.Executed.Count).IsEqualTo(1);
        await Assert.That(progress.OfType<RunProgress.InheritanceAudited>()).IsEmpty();
        await Assert
            .That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Unjudged))
            .IsEqualTo(1);
        await Assert
            .That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Killed))
            .IsEqualTo(9);
        await Assert
            .That(
                pipeline
                    .Saved.Single()
                    .Verdicts.Values.All(verdict => verdict is MutantVerdict.Killed)
            )
            .IsTrue();
    }
}
