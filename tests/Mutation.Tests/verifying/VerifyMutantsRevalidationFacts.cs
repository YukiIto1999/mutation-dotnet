using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class VerifyMutantsResumeFacts
{
    /// <summary>再検証前に停止した走行の暫定生存を継承しないこと</summary>
    [Test]
    public async Task A_review_survival_is_not_journaled_before_requested_revalidation()
    {
        using var fixture = new SnapshotFixture();
        var dying = fixture.Pipeline(
            (plans, control) =>
            {
                if (plans[0].Execution is MutantExecution.Isolated)
                {
                    throw new InvalidOperationException("fresh host did not start");
                }

                var survived = new MutantVerdict.Survived();
                foreach (var plan in plans)
                {
                    control.Settled(plan.MutantId, survived);
                }

                return Results(plans, survived);
            }
        );
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await dying.JudgeAsync(Validating, withBaseline: true)
        );

        var resumed = fixture.Pipeline(
            (plans, _) => Results(plans, new MutantVerdict.Killed("fresh"))
        );
        await resumed.JudgeAsync(Validating, withBaseline: true);

        await Assert.That(Requested(resumed)).IsEquivalentTo([0, 1, 2]);
    }

    /// <summary>新規 host で結果を得られなかった暫定生存を未判定のまま保存すること</summary>
    [Test]
    public async Task A_failed_survivor_revalidation_is_saved_as_pending()
    {
        using var fixture = new SnapshotFixture();
        var pipeline = fixture.Pipeline(
            (plans, _) =>
                Results(
                    plans,
                    plans[0].Execution is MutantExecution.Isolated
                        ? new MutantVerdict.Unjudged(
                            new UnjudgedCause.RunnerFailure("fresh host failed")
                        )
                        : new MutantVerdict.Survived()
                )
        );

        var result = await pipeline.JudgeAsync(Validating, withBaseline: true);

        await Assert.That(pipeline.Executed.Count).IsEqualTo(2);
        await Assert
            .That(
                result.Verdicts.Values.All(v =>
                    v is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure }
                )
            )
            .IsTrue();
        var saved = SnapshotStore.Load(fixture.SnapshotPath)!;
        await Assert.That(saved.CompilationFingerprint).IsNull();
        await Assert
            .That(
                saved
                    .Files.Values.SelectMany(mutants => mutants)
                    .Select(mutant => mutant.Status)
                    .ToArray()
            )
            .IsEquivalentTo(["Pending", "Pending", "Pending"]);
    }

    /// <summary>暫定の生存を新規 host で再検証する review の制御</summary>
    private static ExecutionSettings Validating { get; } =
        FakePipeline.Review with
        {
            ValidateSurvivors = true,
        };
}
