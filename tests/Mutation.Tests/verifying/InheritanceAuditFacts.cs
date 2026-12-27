using Mutation.Application;
using Mutation.Domain;
using static Mutation.Tests.InheritingTarget;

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
        var pipeline = InheritingBothKinds(scene, replayed);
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

    /// <summary>織り込んだ変異 5 件は生存を、単体の source の変異はコンパイルエラーを継承する一対象</summary>
    /// <remarks>どちらの標本も、実行すれば継承した判定と食い違う</remarks>
    /// <param name="scene">単体の source の変異を差し替える参照の場</param>
    /// <param name="replayed">単体の source の変異</param>
    private static FakePipeline InheritingBothKinds(ReferenceScene scene, Mutant[] replayed) =>
        new("Target")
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
}
