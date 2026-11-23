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
        var snapshots = new Snapshots();
        var request = ValidatingRequest(fixture);
        var dying = new ScriptedRuns((plans, control) =>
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
        });
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new VerifyMutants(dying, snapshots).ExecuteAsync(request)
        );

        var resumed = new ScriptedRuns((plans, _) => Results(plans, new MutantVerdict.Killed("fresh")));
        await new VerifyMutants(resumed, snapshots).ExecuteAsync(request);

        await Assert.That(resumed.Requested.Single()).IsEquivalentTo([0, 1, 2]);
    }

    /// <summary>新規 host で結果を得られなかった暫定生存を未判定のまま保存すること</summary>
    [Test]
    public async Task A_failed_survivor_revalidation_is_saved_as_pending()
    {
        using var fixture = new SnapshotFixture();
        var runs = new ScriptedRuns((plans, _) =>
            Results(
                plans,
                plans[0].Execution is MutantExecution.Isolated
                    ? new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("fresh host failed"))
                    : new MutantVerdict.Survived()
            )
        );

        var result = await new VerifyMutants(runs, new Snapshots()).ExecuteAsync(ValidatingRequest(fixture));

        await Assert.That(runs.Requested.Count).IsEqualTo(2);
        await Assert.That(result.Verdicts.Values.All(v => v is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure })).IsTrue();
        var saved = SnapshotStore.Load(fixture.SnapshotPath)!;
        await Assert.That(saved.CompilationFingerprint).IsNull();
        await Assert.That(saved.Files.Values.SelectMany(file => file.Mutants).Select(mutant => mutant.Status).ToArray())
            .IsEquivalentTo(["Pending", "Pending", "Pending"]);
    }

    /// <summary>暫定の生存を新規 host で再検証する review の要求</summary>
    private static VerificationRequest ValidatingRequest(SnapshotFixture fixture) =>
        Request(fixture, withBaseline: true) with { Execution = FakePipeline.Review with { ValidateSurvivors = true } };
}
