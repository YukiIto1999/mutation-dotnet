using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;
using static Mutation.Tests.InputsChangedVerdicts;

namespace Mutation.Tests;

/// <summary>入力の置き換わりが、build の入力を読み直す単体の source の変異の判定だけを止めることの検査</summary>
public sealed class InputsChangedSourceFacts
{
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
}
