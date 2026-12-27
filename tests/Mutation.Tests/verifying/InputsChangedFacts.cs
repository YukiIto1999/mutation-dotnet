using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>判定の間に入力の内容が置き換わったとき、置き換わる前に確定した判定だけを残し、残りを未判定にすることの検査</summary>
public sealed class InputsChangedFacts
{
    /// <summary>変異の実行の途中で配備済みの file が置き換わると、前に確定した判定とその検出の行だけが報告と保存に残り、残りの変異はその file を理由に未判定となり、実行が止まること</summary>
    [Test]
    public async Task Verdicts_settled_after_a_deployed_file_was_replaced_are_left_unjudged()
    {
        var inputs = new ReplaceableInputs();
        var stopped = false;
        var pipeline = new FakePipeline("Target")
        {
            Inputs = inputs,
            Mutants = [.. Enumerable.Range(0, 3).Select(FakePipeline.MutantOf)],
            OnControlled = (plans, control) =>
            {
                control.Settled(plans[0].MutantId, new MutantVerdict.Survived());
                inputs.Replace(InputScope.Deployed, "/deployed/Library.dll");
                control.Settled(plans[1].MutantId, new MutantVerdict.Killed(FakePipeline.TestName));
                stopped = control.Cancellation.IsCancellationRequested;
                return FakePipeline.Verdicts(
                    plans,
                    plan =>
                        plan.MutantId.Value == 0
                            ? new MutantVerdict.Survived()
                            : new MutantVerdict.Killed(FakePipeline.TestName)
                ) with
                {
                    Detections = plans.ToDictionary(
                        plan => plan.MutantId,
                        _ => new DetectionRow([new TestIndex(0)], [], [])
                    ),
                };
            },
        };

        var result = await pipeline.JudgeAsync(FakePipeline.Review);

        await Assert.That(stopped).IsTrue();
        await Assert.That(result.Verdicts[new MutantId(0)]).IsEqualTo(new MutantVerdict.Survived());
        await Assert
            .That(Replaced(result))
            .IsEquivalentTo([(1, "/deployed/Library.dll"), (2, "/deployed/Library.dll")]);
        await Assert.That(result.Detections.Keys).IsEquivalentTo([new MutantId(0)]);
        await Assert
            .That(pipeline.Appended)
            .IsEquivalentTo([(new MutantId(0), (MutantVerdict)new MutantVerdict.Survived())]);
        await Assert.That(pipeline.Saved.Single().Verdicts).IsEquivalentTo(result.Verdicts);
    }

    /// <summary>変異の生成の後に source だけが置き換わると、織り込んだ変異の判定は残り、build の入力を読み直す単体の source の変異だけが未判定になること</summary>
    [Test]
    public async Task An_edited_source_only_stops_the_mutants_that_are_built_from_source()
    {
        var inputs = new ReplaceableInputs();
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        var pipeline = Replaying(
            scene,
            inputs,
            _ =>
            {
                inputs.Replace(InputScope.Everything, "/work/Target.cs");
                return Result.Succeeded(FakePipeline.ProfileOf([FakePipeline.MutantOf(0)]));
            }
        );

        var result = await pipeline.JudgeAsync(FakePipeline.Review);

        await Assert
            .That(result.Verdicts[new MutantId(0)])
            .IsEqualTo(new MutantVerdict.Killed(FakePipeline.TestName));
        await Assert.That(Replaced(result)).IsEquivalentTo([(1, "/work/Target.cs")]);
    }

    /// <summary>単体の source の検査が file の失敗で終わったとき、入力が置き換わっていれば未判定の理由になり、置き換わっていなければ失敗のまま伝わること</summary>
    /// <param name="replaced">入力も置き換わったか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_file_error_is_explained_only_by_a_replaced_input(bool replaced)
    {
        var inputs = new ReplaceableInputs();
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];
        scene.OnRun = _ =>
        {
            if (replaced)
            {
                inputs.Replace(InputScope.Everything, "/work/Target.cs");
            }

            throw new FileNotFoundException("gone");
        };
        var pipeline = Replaying(scene, inputs, observe: null);

        if (replaced)
        {
            await Assert
                .That(Replaced(await pipeline.JudgeAsync(FakePipeline.Review)))
                .IsEquivalentTo([(1, "/work/Target.cs")]);
        }
        else
        {
            await Assert
                .That(async () =>
                {
                    await pipeline.JudgeAsync(FakePipeline.Review);
                })
                .Throws<FileNotFoundException>();
        }
    }

    /// <summary>入力が置き換わった後に、先に伝えた判定が取り下げられるか別の判定に代わると、どちらの判定も採らず、記録から取り下げること</summary>
    /// <param name="withdrawn">取り下げか。偽なら別の判定への置き換え</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_verdict_revised_after_the_replacement_is_withdrawn_from_the_journal(
        bool withdrawn
    )
    {
        var inputs = new ReplaceableInputs();
        var notRun = new MutantVerdict.Unjudged(new UnjudgedCause.NotRun());
        var pipeline = new FakePipeline("Target")
        {
            Inputs = inputs,
            OnControlled = (plans, control) =>
            {
                var id = plans.Single().MutantId;
                control.Settled(id, new MutantVerdict.Killed(FakePipeline.TestName));
                inputs.Replace(InputScope.Deployed, "/deployed/Library.dll");
                control.Settled(id, withdrawn ? notRun : new MutantVerdict.Survived());
                return FakePipeline.Verdicts(plans, _ => new MutantVerdict.Survived());
            },
        };

        var result = await pipeline.JudgeAsync(FakePipeline.Review);

        await Assert
            .That(pipeline.Appended.Select(entry => entry.Verdict).ToArray())
            .IsEquivalentTo(
                new MutantVerdict[] { new MutantVerdict.Killed(FakePipeline.TestName), notRun },
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
        await Assert.That(Replaced(result)).IsEquivalentTo([(0, "/deployed/Library.dll")]);
    }

    /// <summary>継承の照合の途中で入力が置き換わった走行は、確かめ終えた標本があっても、残りの標本を未判定のまま報告し、残りを実行し直さず、継承した判定を全て次の走行へ残すこと</summary>
    /// <param name="settled">二件の標本のうち、置き換わる前に継承した判定と一致した件数</param>
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task A_replaced_input_during_the_audit_keeps_the_inherited_verdicts(int settled)
    {
        var inputs = new ReplaceableInputs();
        var pipeline = new FakePipeline("Target")
        {
            Inputs = inputs,
            Mutants = [.. Enumerable.Range(0, 20).Select(FakePipeline.MutantOf)],
            OnInherit = mutants =>
                mutants.ToDictionary(
                    mutant => mutant.Id,
                    _ => (MutantVerdict)new MutantVerdict.Survived()
                ),
            OnControlled = (plans, control) =>
            {
                foreach (var plan in plans.Take(settled))
                {
                    control.Settled(plan.MutantId, new MutantVerdict.Survived());
                }

                inputs.Replace(InputScope.Deployed, "/deployed/Library.dll");
                return FakePipeline.Detecting(plans);
            },
        };

        var result = await pipeline.JudgeAsync(
            new ExecutionSettings(1, false, false, false),
            withBaseline: true
        );

        await Assert.That(pipeline.Executed.Count).IsEqualTo(1);
        await Assert.That(Replaced(result).Length).IsEqualTo(2 - settled);
        await Assert
            .That(result.Verdicts.Values.Count(verdict => verdict is MutantVerdict.Survived))
            .IsEqualTo(18 + settled);
        await Assert
            .That(
                pipeline
                    .Saved.Single()
                    .Verdicts.Values.All(verdict => verdict is MutantVerdict.Survived)
            )
            .IsTrue();
    }

    /// <summary>利用者の取り消しで止まった変異は、その後に入力が置き換わっても取り消しを理由に残すこと</summary>
    [Test]
    public async Task A_cancelled_mutant_keeps_its_cause_when_the_inputs_change_afterwards()
    {
        using var cancellation = new CancellationTokenSource();
        var inputs = new ReplaceableInputs();
        var pipeline = new FakePipeline("Target")
        {
            Inputs = inputs,
            OnExecute = plans =>
            {
                cancellation.Cancel();
                inputs.Replace(InputScope.Deployed, "/deployed/Library.dll");
                return FakePipeline.Verdicts(
                    plans,
                    _ => new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted())
                );
            },
        };

        var result = await pipeline.JudgeAsync(
            FakePipeline.Review,
            cancellation: cancellation.Token
        );

        await Assert
            .That(result.Verdicts.Values.Single())
            .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()));
    }

    /// <summary>織り込んだ変異 0 と、単体の source で判定する変異 1 を持つ一対象</summary>
    /// <param name="scene">基準経路の代役</param>
    /// <param name="inputs">入力の見張り</param>
    /// <param name="observe">基準実行の結果。不在なら成功</param>
    private static FakePipeline Replaying(
        ReferenceScene scene,
        IInputWatch inputs,
        Func<string, Result<BaselineProfile, PipelineFailure>>? observe
    ) =>
        new("Target")
        {
            Inputs = inputs,
            SourceOnly = [SourceFallbackHarness.Member(1, "k1")],
            Engine = new ReplayReference(scene, scene, scene, scene, scene),
            OnObserve = observe,
        };

    /// <summary>入力の置き換わりを理由に未判定となった変異の連番と、置き換わった file</summary>
    private static (int Id, string Paths)[] Replaced(TargetResult result) =>
        [
            .. result
                .Verdicts.Where(pair =>
                    pair.Value is MutantVerdict.Unjudged { Cause: UnjudgedCause.InputsChanged }
                )
                .Select(pair =>
                    (
                        pair.Key.Value,
                        string.Join(
                            ",",
                            (
                                (UnjudgedCause.InputsChanged)
                                    ((MutantVerdict.Unjudged)pair.Value).Cause
                            ).Paths
                        )
                    )
                ),
        ];
}
