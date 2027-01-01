using Mutation.Application;
using Mutation.Domain;
using static Mutation.Tests.InputsChangedVerdicts;

namespace Mutation.Tests;

/// <summary>判定の間に入力の内容が置き換わったときに置き換わる前に確定した判定だけを残して残りを未判定にすることの検査</summary>
public sealed class InputsChangedFacts
{
    /// <summary>
    /// 変異の実行の途中で配備済みの file が置き換わるとそれまでに確定した判定とその検出の行だけが報告と保存に残ること
    /// 残りの変異はその file を理由に未判定となり実行が止まること
    /// </summary>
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

    /// <summary>先に伝えた判定が入力の置き換わり後に取り下げられるか別の判定に代わるとどちらの判定も採らず記録から取り下げること</summary>
    /// <param name="withdrawn">取り下げなら真(偽なら別の判定への置き換え)</param>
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

    /// <summary>継承の照合の途中で入力が置き換わった走行は確かめ終えた標本があっても残りの標本を未判定のまま報告し残りを実行し直さず継承した判定を全て次の走行へ残すこと</summary>
    /// <param name="settled">二件の標本のうち置き換わる前に継承した判定と一致した件数</param>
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

    /// <summary>利用者の取り消しで止まった変異はその後に入力が置き換わっても取り消しを理由に残すこと</summary>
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
}
