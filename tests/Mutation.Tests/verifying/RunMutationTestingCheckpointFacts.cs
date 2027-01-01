using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>再開記録を開いた走行が全対象の入力指紋をそろえたときだけ記録を受理し中断せず終えた走行だけを確定することの検査</summary>
public sealed partial class RunMutationTestingCheckpointFacts
{
    /// <summary>準備に失敗した対象か build し直す全 project の入力を確かめられない対象があれば記録に指紋を渡さずどの対象も検査せず確かめられない入力を挙げて走行を拒むこと</summary>
    /// <param name="unverifiable">
    /// 確かめられない理由
    /// prepare は準備の失敗・identity は対象の入力・replay は参照先の入力
    /// </param>
    [Test]
    [Arguments("prepare")]
    [Arguments("identity")]
    [Arguments("replay")]
    public async Task An_unverifiable_target_refuses_the_checkpoint_before_any_target_runs(
        string unverifiable
    )
    {
        var prepareFails = unverifiable == "prepare";
        var identity =
            unverifiable == "replay"
                ? Result.Succeeded(
                    FakePipeline.IdentityOf("B") with
                    {
                        Replay = UnverifiedInputs.Digest(null),
                    }
                )
                : UnverifiedInputs.Identity;
        var fake = new FakePipeline("A", "B");
        var requests = fake.TargetRequests();
        PipelineFailure expected = prepareFails
            ? new PipelineFailure.CompilationUnresolved(
                requests[1].ProjectPath,
                "参照を解決できない"
            )
            : new PipelineFailure.ContinuationUnavailable(
                "対象の入力の指紋を取得できません: /work/input.dll (読めない)"
            );
        Result<PreparedTarget, PipelineFailure> unverified = prepareFails
            ? Result.Failed<PipelineFailure>(expected)
            : Result.Succeeded<PreparedTarget>(new Unverified(requests[1], identity));
        Result<PreparedTarget, PipelineFailure> verified = Result.Succeeded<PreparedTarget>(
            new Unverified(requests[0], Result.Succeeded(FakePipeline.IdentityOf("A")))
        );
        var source = new Preparation(verified, unverified);
        var checkpoint = new Checkpoint();
        var progress = new List<RunProgress>();

        var result = await fake.WorkflowOf(source)
            .ExecuteAsync(fake.Request() with { Checkpoint = checkpoint }, progress.Add);

        await Assert.That(result.IsFailed(out var failed, out _)).IsTrue();
        await Assert.That(failed.Failure).IsEqualTo(expected);
        await Assert.That(checkpoint.Accepted).IsEmpty();
        await Assert.That(progress.OfType<RunProgress.CheckpointReady>()).IsEmpty();
        await Assert.That(checkpoint.Finished).IsEqualTo(0);
    }

    /// <summary>記録は対象順の指紋で受理し受理を拒めば検査せずに失敗し確定に失敗した走行は失敗として返すこと</summary>
    [Test]
    [Arguments("accepted")]
    [Arguments("refused")]
    [Arguments("unfinished")]
    public async Task A_checkpoint_is_accepted_with_target_fingerprints_and_finished_after_a_complete_run(
        string outcome
    )
    {
        var fake = new FakePipeline("A", "B");
        var refusal = new PipelineFailure.ContinuationUnavailable(
            "入力の指紋が前の試行と一致しません"
        );
        var unfinished = new PipelineFailure.ContinuationUnavailable("確定を書けない");
        var checkpoint = new Checkpoint
        {
            Refusal = outcome == "refused" ? refusal : null,
            FinishFailure = outcome == "unfinished" ? unfinished : null,
        };
        var progress = new List<RunProgress>();

        var result = await fake.Workflow.ExecuteAsync(
            fake.Request() with
            {
                Checkpoint = checkpoint,
            },
            progress.Add
        );

        var accepted = outcome != "refused";
        string[] tokens = accepted ? [checkpoint.Token] : [];
        string[] generated = accepted ? ["A", "B"] : [];
        PipelineFailure? expected =
            outcome == "refused" ? refusal : FinishedFailure(outcome, unfinished);
        PipelineFailure? failure = result.IsFailed(out var failed, out _) ? failed.Failure : null;
        await Assert
            .That(checkpoint.Accepted.Single())
            .IsEquivalentTo(
                ["fingerprint:A\nreplay:A", "fingerprint:B\nreplay:B"],
                CollectionOrdering.Matching
            );
        await Assert
            .That(progress.OfType<RunProgress.CheckpointReady>().Select(ready => ready.Token))
            .IsEquivalentTo(tokens);
        await Assert.That(fake.Generated).IsEquivalentTo(generated, CollectionOrdering.Matching);
        await Assert.That(checkpoint.Finished).IsEqualTo(accepted ? 1 : 0);
        await Assert.That(failure).IsEqualTo(expected);
    }

    /// <summary>対象の指定の矛盾か準備の失敗で走れない走行は全対象の失敗を報告に書くが再開した試行だけは前の試行の報告を残すこと</summary>
    /// <param name="conflict">対象の指定の矛盾で走れない場合は真(偽なら準備の失敗)</param>
    /// <param name="checkpoint">
    /// 再開記録の状態
    /// none・fresh・resume のどれか
    /// </param>
    [Test]
    [Arguments(true, "none")]
    [Arguments(true, "fresh")]
    [Arguments(true, "resume")]
    [Arguments(false, "none")]
    [Arguments(false, "fresh")]
    [Arguments(false, "resume")]
    public async Task A_run_that_cannot_start_reports_unless_it_resumes(
        bool conflict,
        string checkpoint
    )
    {
        var fake = new FakePipeline("A");
        var request = fake.Request() with
        {
            Checkpoint =
                checkpoint == "none" ? null : new Checkpoint { IsResume = checkpoint == "resume" },
            Targets = conflict
                ? [.. fake.TargetRequests(), .. fake.TargetRequests()]
                : fake.TargetRequests(),
        };
        Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure> failed =
            Result.Failed<PipelineFailure>(new PipelineFailure.BuildFailed("error CS0001"));
        var source = conflict ? (IMutantSource)fake : new Preparation(failed);

        var result = await fake.WorkflowOf(source).ExecuteAsync(request, _ => { });

        await Assert.That(result.IsFailed(out _, out _)).IsTrue();
        await Assert.That(fake.Written.Count).IsEqualTo(checkpoint == "resume" ? 0 : 1);
    }

    /// <summary>
    /// 再開記録を持つ走行は今回専用の置き場の指定を無視して記録の置き場を使うこと
    /// 記録の無い走行は中間物だけを今回専用の置き場に置き判定は次の走行が読む出力先に保存すること
    /// </summary>
    /// <param name="withCheckpoint">再開記録を持つか</param>
    /// <param name="work">対象間で共有する build の中間物の置き場</param>
    /// <param name="mutated">対象の変異 assembly の置き場</param>
    /// <param name="saved">判定の保存先(出力先からの相対か絶対の path)</param>
    [Test]
    [Arguments(
        true,
        "/checkpoint/work",
        "/checkpoint/attempt/mutated/A",
        "/checkpoint/attempt/work/A/snapshot.json"
    )]
    [Arguments(false, "/scratch/work", "/scratch/mutated/A", "work/A/snapshot.json")]
    public async Task A_checkpoint_takes_the_place_of_the_scratch_directory(
        bool withCheckpoint,
        string work,
        string mutated,
        string saved
    )
    {
        var fake = new FakePipeline("A");
        var request = fake.Request() with
        {
            Checkpoint = withCheckpoint ? new Checkpoint() : null,
            ScratchDirectory = "/scratch",
        };

        var result = await fake.Workflow.ExecuteAsync(request, _ => { });

        await Assert.That(result.IsFailed(out _, out _)).IsFalse();
        var (_, _, layout) = fake.Prepared.Single();
        await Assert.That(layout.WorkDirectory).IsEqualTo(work);
        await Assert.That(fake.Launches[0].MutatedDirectory).IsEqualTo(mutated);
        await Assert
            .That(fake.Saved.Single().SnapshotPath)
            .IsEqualTo(Path.Combine(request.OutputDirectory, saved));
    }

    /// <summary>確定に失敗した場合だけの失敗</summary>
    /// <param name="outcome">走行の結末の名前</param>
    /// <param name="unfinished">確定の失敗</param>
    /// <returns>確定に失敗した走行ならその失敗</returns>
    private static PipelineFailure? FinishedFailure(string outcome, PipelineFailure unfinished) =>
        outcome == "unfinished" ? unfinished : null;
}
