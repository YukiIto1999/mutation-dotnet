using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>止まった走行の確定済みの判定から、同じ入口で続きを実行できることの検査</summary>
public sealed partial class VerifyMutantsResumeFacts
{
    /// <summary>判定を確定した後に落ちた走行の続きが、確定済みの変異を飛ばして残りだけを実行すること</summary>
    [Test]
    public async Task The_next_run_executes_only_the_mutants_the_dead_run_never_settled()
    {
        using var fixture = new SnapshotFixture();
        var dying = fixture.Pipeline(
            (plans, control) =>
            {
                control.Settled(
                    plans[0].MutantId,
                    new MutantVerdict.Killed(SnapshotFixture.TestName)
                );
                control.Settled(plans[1].MutantId, new MutantVerdict.Survived());
                throw new InvalidOperationException("worker host died");
            }
        );
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await dying.JudgeAsync(FakePipeline.Review, withBaseline: true)
        );

        var resuming = fixture.Pipeline(
            (plans, _) => Results(plans, new MutantVerdict.Killed("later"))
        );
        var result = await resuming.JudgeAsync(FakePipeline.Review, withBaseline: true);

        await Assert.That(Requested(dying)).IsEquivalentTo([0, 1, 2]);
        await Assert.That(Requested(resuming)).IsEquivalentTo([2]);
        await Assert
            .That(result.Verdicts[new MutantId(0)])
            .IsEqualTo(new MutantVerdict.Killed(SnapshotFixture.TestName));
        await Assert.That(result.Verdicts[new MutantId(1)]).IsEqualTo(new MutantVerdict.Survived());
        await Assert
            .That(result.Verdicts[new MutantId(2)])
            .IsEqualTo(new MutantVerdict.Killed("later"));
        await Assert.That(File.Exists(fixture.JournalPath)).IsFalse();
        await Assert
            .That(
                new Snapshots().TryRebuild(
                    fixture.SnapshotPath,
                    SnapshotFixture.Identity,
                    SnapshotFixture.TargetName
                )
            )
            .IsNotNull();
    }

    /// <summary>判定を確定できなかった変異を持つ走行の保存が、続きの実行でその変異だけを実行させること</summary>
    [Test]
    public async Task Unjudged_mutants_of_a_finished_run_are_the_only_ones_the_next_run_executes()
    {
        using var fixture = new SnapshotFixture();
        var first = fixture.Pipeline(
            (plans, control) =>
            {
                control.Settled(plans[0].MutantId, new MutantVerdict.Survived());
                return FakePipeline.Verdicts(
                    plans,
                    plan =>
                        plan.MutantId.Value switch
                        {
                            0 => new MutantVerdict.Survived(),
                            1 => new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()),
                            _ => new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()),
                        }
                );
            }
        );

        var partial = await first.JudgeAsync(FakePipeline.Review);
        var second = fixture.Pipeline(
            (plans, _) => Results(plans, new MutantVerdict.Killed("later"))
        );
        var complete = await second.JudgeAsync(FakePipeline.Review, withBaseline: true);

        await Assert
            .That(partial.Verdicts.Values.Count(v => v is MutantVerdict.Unjudged))
            .IsEqualTo(2);
        await Assert.That(Requested(second)).IsEquivalentTo([1, 2]);
        await Assert.That(complete.Verdicts.Values.Any(v => v is MutantVerdict.Unjudged)).IsFalse();
        await Assert
            .That(complete.Verdicts[new MutantId(0)])
            .IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>入力の閉包の同一性が前回と違う、または示せない走行が、前回の判定を継承せず、全ての変異を実行し直すこと</summary>
    /// <remarks>前回の保存は同じファイルと同じ被覆を持つので、閉包の同一性だけが継承を止める</remarks>
    /// <param name="closure">今回の入力の閉包の同一性。空なら入力を読めず、前回の走行が同一性を持たない</param>
    /// <returns>走行まで含む非同期検査</returns>
    [Test]
    [Arguments("another-closure")]
    [Arguments("")]
    public async Task A_closure_identity_that_differs_or_is_unknown_makes_the_next_run_execute_every_mutant(
        string closure
    )
    {
        using var fixture = new SnapshotFixture();
        var first = fixture.Pipeline(
            (plans, _) => Results(plans, new MutantVerdict.Killed("first"))
        );
        await first.JudgeAsync(FakePipeline.Review);
        if (closure.Length == 0)
        {
            var request = fixture.Request([
                .. fixture.Mutants.Select(mutant =>
                    (mutant.Id.Value, (MutantVerdict)new MutantVerdict.Killed("first"))
                ),
            ]);
            new Snapshots()
                .Begin(request with { Identity = null })
                .Commit(request with { Identity = null });
        }

        var second = fixture.Pipeline(
            (plans, _) => Results(plans, new MutantVerdict.Killed("second")),
            WithClosure(closure)
        );
        var result = await second.JudgeAsync(FakePipeline.Review, withBaseline: true);

        await Assert.That(Requested(second)).IsEquivalentTo([0, 1, 2]);
        await Assert
            .That(
                result.Verdicts.Values.All(verdict =>
                    verdict is MutantVerdict.Killed { KillerTest: "second" }
                )
            )
            .IsTrue();
    }

    /// <summary>止まった走行の保存が、入力の閉包の同一性を持ち、同じ同一性の走行だけが続きを実行できること</summary>
    [Test]
    public async Task A_stopped_run_is_continued_only_by_a_run_with_the_same_closure_identity()
    {
        using var fixture = new SnapshotFixture();
        var dying = fixture.Pipeline(
            (plans, control) =>
            {
                control.Settled(
                    plans[0].MutantId,
                    new MutantVerdict.Killed(SnapshotFixture.TestName)
                );
                throw new InvalidOperationException("worker host died");
            }
        );
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await dying.JudgeAsync(FakePipeline.Review)
        );

        var other = fixture.Pipeline(
            (plans, _) => Results(plans, new MutantVerdict.Killed("other")),
            WithClosure("another-closure")
        );
        await other.JudgeAsync(FakePipeline.Review, withBaseline: true);

        await Assert.That(Requested(other)).IsEquivalentTo([0, 1, 2]);
    }

    /// <summary>計画した全件に同じ判定を返す実行結果</summary>
    private static OrchestrationResult Results(
        IReadOnlyList<MutantPlan> plans,
        MutantVerdict verdict
    ) => FakePipeline.Verdicts(plans, _ => verdict);

    /// <summary>一度だけ求められた実行の、変異の連番の列</summary>
    private static IEnumerable<int> Requested(FakePipeline pipeline) =>
        pipeline.Executed.Single().Select(plan => plan.MutantId.Value);

    /// <summary>この環境と違う入力の、再利用の同一性。閉包が違えば、それを含む他の同一性も違う</summary>
    private static ReuseIdentity WithClosure(string closure) =>
        new(closure, $"fingerprint of {closure}", $"replay of {closure}");
}
