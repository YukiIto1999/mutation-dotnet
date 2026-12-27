using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Tests;

public sealed partial class InheritanceFacts
{
    /// <summary>strict が継承した判定の一割を切り上げた件数だけ実行し直して一致を確かめ、残りを継承し、前回の検出テストは読まないこと</summary>
    /// <param name="inherited">継承できた判定の件数</param>
    /// <param name="sampled">実行し直す件数</param>
    [Test]
    [Arguments(10, 1)]
    [Arguments(15, 2)]
    public async Task Strict_reruns_a_sample_of_inherited_verdicts_and_keeps_the_rest_when_it_agrees(
        int inherited,
        int sampled
    )
    {
        var pipeline = Inheriting(inherited, new MutantVerdict.Killed("earlier"));
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict, withBaseline: true, progress);

        await Assert.That(pipeline.PriorKillersRead).IsEqualTo(0);
        await Assert.That(pipeline.Executed.Single().Count).IsEqualTo(sampled);
        await Assert
            .That(progress.OfType<RunProgress.VerdictsInherited>().Single().Count)
            .IsEqualTo(inherited - sampled);
        await Assert
            .That(progress.OfType<RunProgress.InheritanceAudited>().Single())
            .IsEqualTo(new RunProgress.InheritanceAudited(sampled, 0));
        await Assert
            .That(
                result.Verdicts.Values.Count(verdict =>
                    verdict is MutantVerdict.Killed { KillerTest: "earlier" }
                )
            )
            .IsEqualTo(inherited - sampled);
        await Assert.That(result.InheritedMutantIds!.Count).IsEqualTo(inherited - sampled);
        await Assert.That(progress.OfType<RunProgress.SourceRouted>()).IsEmpty();
        await Assert.That(pipeline.Saved.Single().Verdicts).IsEquivalentTo(result.Verdicts);
    }

    /// <summary>照合が食い違えば、織り込んだ変異と単体の source の変異のどちらが標本でも、両方の継承をやめて全件を実行し、確かめた判定だけを記録に残すこと</summary>
    [Test]
    public async Task A_disagreeing_sample_reruns_every_inherited_mutant_of_both_kinds()
    {
        var scene = new ReferenceScene();
        Mutant[] replayed =
        [
            .. Enumerable.Range(10, 5).Select(id => SourceFallbackHarness.Member(id, $"k{id}")),
        ];
        scene.Candidates = [.. replayed.Select(mutant => scene.Candidate(mutant.ReferenceKey))];
        var pipeline = new FakePipeline("Target")
        {
            Mutants = [.. Enumerable.Range(0, 5).Select(FakePipeline.MutantOf)],
            SourceOnly = replayed,
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            OnInherit = mutants =>
                mutants.ToDictionary(
                    mutant => mutant.Id,
                    mutant =>
                        mutant.ReferenceKey is null
                            ? new MutantVerdict.Survived()
                            : (MutantVerdict)new MutantVerdict.CompileError("CS0019")
                ),
        };
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict, withBaseline: true, progress);

        await Assert
            .That(progress.OfType<RunProgress.InheritanceAudited>().Single())
            .IsEqualTo(new RunProgress.InheritanceAudited(1, 1));
        await Assert
            .That(result.Verdicts)
            .IsEquivalentTo(
                Enumerable
                    .Range(0, 5)
                    .Select(id =>
                        KeyValuePair.Create(
                            new MutantId(id),
                            (MutantVerdict)new MutantVerdict.Killed(FakePipeline.TestName)
                        )
                    )
                    .Concat(
                        replayed.Select(mutant =>
                            KeyValuePair.Create(
                                mutant.Id,
                                (MutantVerdict)new MutantVerdict.Survived()
                            )
                        )
                    )
                    .ToDictionary()
            );
        await Assert.That(result.InheritedMutantIds ?? new HashSet<MutantId>()).IsEmpty();
        await Assert.That(pipeline.Executed.Sum(plans => plans.Count)).IsEqualTo(5);
        await Assert
            .That(scene.Builds.Count(build => build.Built != ReferenceScene.Original))
            .IsEqualTo(5);
        await Assert
            .That(
                pipeline
                    .Begun[1]
                    .Verdicts.Values.Count(verdict => verdict is not MutantVerdict.Unjudged)
            )
            .IsEqualTo(1);
        await Assert.That(pipeline.Saved.Single().Verdicts).IsEquivalentTo(result.Verdicts);
    }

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

    /// <summary>機の負荷で確かめられなかった標本は継承した判定を保ち、一件も確かめられなければ継承を裏付けられないので全件を実行すること</summary>
    /// <param name="settled">二件の標本のうち判定を確かめられた件数</param>
    /// <param name="executed">実行の回ごとの変異の件数</param>
    [Test]
    [Arguments(1, new[] { 2 })]
    [Arguments(0, new[] { 2, 18 })]
    public async Task A_sample_the_machine_could_not_measure_supports_nothing(
        int settled,
        int[] executed
    )
    {
        var rounds = 0;
        var pipeline = Inheriting(
            20,
            new MutantVerdict.Killed("earlier"),
            plans =>
            {
                var measured =
                    rounds++ == 0
                        ? plans.Take(settled).Select(plan => plan.MutantId).ToHashSet()
                        : [.. plans.Select(plan => plan.MutantId)];
                return FakePipeline.Verdicts(
                    plans,
                    plan =>
                        measured.Contains(plan.MutantId)
                            ? new MutantVerdict.Killed("fresh")
                            : new MutantVerdict.Unjudged(new UnjudgedCause.ContendedTimeout(1))
                );
            }
        );
        var progress = new List<RunProgress>();

        var result = await pipeline.JudgeAsync(Strict, withBaseline: true, progress);

        await Assert
            .That(pipeline.Executed.Select(plans => plans.Count).ToArray())
            .IsEquivalentTo(executed);
        await Assert
            .That(progress.OfType<RunProgress.InheritanceAudited>().Single())
            .IsEqualTo(new RunProgress.InheritanceAudited(settled, 0));
        await Assert
            .That(
                result.Verdicts.Values.Count(verdict =>
                    verdict is MutantVerdict.Killed { KillerTest: "earlier" }
                )
            )
            .IsEqualTo(settled == 0 ? 0 : 19);
        await Assert
            .That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Unjudged))
            .IsEqualTo(settled == 0 ? 2 : 0);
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

    /// <summary>織り込んだ変異だけを持ち、その全件が同じ判定を継承できる一対象</summary>
    /// <param name="count">変異の件数</param>
    /// <param name="verdict">継承する判定</param>
    /// <param name="execute">実行の結果。不在なら全件を検出する</param>
    private static FakePipeline Inheriting(
        int count,
        MutantVerdict verdict,
        Func<IReadOnlyList<MutantPlan>, OrchestrationResult>? execute = null
    ) =>
        new("Target")
        {
            Mutants = [.. Enumerable.Range(0, count).Select(FakePipeline.MutantOf)],
            OnInherit = All(verdict),
            OnExecute = execute,
        };
}
