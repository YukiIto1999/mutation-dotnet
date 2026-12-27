using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>変異の判定が始まる前に入力の内容が置き換わった対象を、変異を実行せずに、置き換わった file を理由とする失敗にすることの検査</summary>
public sealed class InputsReplacedEarlyFacts
{
    /// <summary>変異の生成の間に source が置き換わった対象は、生成が file の失敗で終わっても成功しても、元のテストを実行せずに失敗となり、残りの対象の検査は続くこと</summary>
    /// <param name="thrown">生成が、消えた file の例外で終わったか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_target_whose_source_was_replaced_during_generation_fails(bool thrown)
    {
        var inputs = new ReplaceableInputs();
        var pipeline = new FakePipeline("Target", "Next")
        {
            Inputs = inputs,
            OnGenerate = () =>
            {
                inputs.Replace(InputScope.Everything, "/work/Target.cs");
                if (thrown)
                {
                    throw new FileNotFoundException("gone");
                }
            },
        };

        _ = await pipeline.Workflow.ExecuteAsync(pipeline.Request(), _ => { });

        await Assert
            .That(Replaced(pipeline))
            .IsEquivalentTo(["/work/Target.cs", "/work/Target.cs"]);
        await Assert.That(pipeline.Observed).IsEmpty();
    }

    /// <summary>判定の前に配備済みの file が置き換わった対象は、変異を実行せずに失敗となり、基準実行の失敗より先に置き換わりを伝えること</summary>
    /// <param name="passed">置き換わった file での基準実行が成功したか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_target_whose_deployed_file_was_replaced_during_the_baseline_fails(
        bool passed
    )
    {
        var inputs = new ReplaceableInputs();
        var pipeline = new FakePipeline("Target")
        {
            Inputs = inputs,
            OnObserve = _ =>
            {
                inputs.Replace(InputScope.Deployed, "/deployed/Library.dll");
                return passed
                    ? Result.Succeeded(FakePipeline.ProfileOf([FakePipeline.MutantOf(0)]))
                    : Result.Failed<PipelineFailure>(new PipelineFailure.WorkerFailed("exited"));
            },
        };

        var run = await pipeline.Workflow.ExecuteAsync(pipeline.Request(), _ => { });

        await Assert.That(Replaced(pipeline)).IsEquivalentTo(["/deployed/Library.dll"]);
        await Assert.That(pipeline.Executed).IsEmpty();
        await Assert.That(run.IsFailed(out _, out var result) || result.IsComplete).IsFalse();
    }

    /// <summary>前回の保存と完全に一致した対象も、照合の後に source が置き換わっていれば、前回の結果を報告せずに失敗となること</summary>
    [Test]
    public async Task A_reused_result_fails_when_a_source_was_replaced_after_the_match()
    {
        var inputs = new ReplaceableInputs();
        var pipeline = new FakePipeline("Target")
        {
            Inputs = inputs,
            OnRebuild = name =>
            {
                inputs.Replace(InputScope.Everything, "/work/Target.cs");
                return FakePipeline.RebuiltResult(name, [FakePipeline.MutantOf(0)]);
            },
        };

        _ = await pipeline.Workflow.ExecuteAsync(
            pipeline.Request(withBaseline: true, FakePipeline.Review),
            _ => { }
        );

        await Assert.That(Replaced(pipeline)).IsEquivalentTo(["/work/Target.cs"]);
        await Assert.That(pipeline.Written.Single().Result.Completed).IsEmpty();
        await Assert.That(pipeline.Generated).IsEmpty();
    }

    /// <summary>報告した全ての失敗が理由とする、置き換わった file。失敗した対象の順</summary>
    private static IEnumerable<string> Replaced(FakePipeline pipeline) =>
        pipeline
            .Written.Single()
            .Result.FailedTargets.SelectMany(failed =>
                ((PipelineFailure.InputsChanged)failed.Failure).Paths
            );
}
