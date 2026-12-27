using Mutation.Application;
using Mutation.Domain;
using TUnit.Assertions.Enums;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>再開記録を占有した走行が、全対象の入力指紋をそろえたときだけ記録を受理し、中断せず終えた走行だけを確定することの検査</summary>
public sealed class RunMutationTestingCheckpointFacts
{
    /// <summary>準備に失敗した対象か、build し直す全 project の入力を確かめられない対象があれば、記録に指紋を渡さず、どの対象も検査せずに走行を拒むこと</summary>
    /// <param name="unverifiable">確かめられない理由。prepare は準備の失敗、identity は同一性の不在、replay は参照先の入力の不在</param>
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
            unverifiable == "replay" ? new ReuseIdentity("closure:B", "fingerprint:B", null) : null;
        var fake = new FakePipeline("A", "B");
        var requests = fake.TargetRequests();
        PipelineFailure expected = prepareFails
            ? new PipelineFailure.CompilationUnresolved(
                requests[1].ProjectPath,
                "参照を解決できない"
            )
            : new PipelineFailure.ContinuationUnavailable("対象の入力の指紋を取得できません");
        Result<PreparedTarget, PipelineFailure> unverified = prepareFails
            ? Result.Failed<PipelineFailure>(expected)
            : Result.Succeeded<PreparedTarget>(new Unverified(requests[1], identity));
        Result<PreparedTarget, PipelineFailure> verified = Result.Succeeded<PreparedTarget>(
            new Unverified(requests[0], new ReuseIdentity("closure:A", "fingerprint:A", "replay:A"))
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

    /// <summary>記録は対象順の指紋で受理し、受理を拒めば検査せずに失敗し、確定に失敗した走行は失敗として返すこと</summary>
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

    /// <summary>対象の指定の矛盾か準備の失敗で走れない走行は、全対象の失敗を報告に書くが、再開した試行だけは前の試行の報告を残すこと</summary>
    /// <param name="conflict">対象の指定の矛盾で走れないか。偽なら準備の失敗</param>
    /// <param name="checkpoint">再開記録の状態。none、fresh、resume のどれか</param>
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
    /// 再開記録を持つ走行は、今回専用の置き場の指定を無視して記録の置き場を使い、
    /// 記録の無い走行は、中間物だけを今回専用の置き場に置き、判定は次の走行が読む出力先に保存すること
    /// </summary>
    /// <param name="withCheckpoint">再開記録を持つか</param>
    /// <param name="work">対象間で共有する build の中間物の置き場</param>
    /// <param name="mutated">対象の変異 assembly の置き場</param>
    /// <param name="saved">判定の保存先。出力先からの相対か絶対の path</param>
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
    /// <returns>確定に失敗した走行なら、その失敗</returns>
    private static PipelineFailure? FinishedFailure(string outcome, PipelineFailure unfinished) =>
        outcome == "unfinished" ? unfinished : null;

    /// <summary>入力指紋の受理と確定の結末を決め、呼び出しを記録する再開記録</summary>
    private sealed class Checkpoint : IRunCheckpoint
    {
        /// <inheritdoc/>
        public string Token => "0123456789abcdef";

        /// <inheritdoc/>
        public bool IsResume { get; init; }

        /// <inheritdoc/>
        public string WorkDirectory => "/checkpoint/work";

        /// <inheritdoc/>
        public string AttemptDirectory => "/checkpoint/attempt";

        /// <summary>指紋の受理の失敗。不在なら受理する</summary>
        public PipelineFailure? Refusal { get; init; }

        /// <summary>確定の失敗。不在なら確定する</summary>
        public PipelineFailure? FinishFailure { get; init; }

        /// <summary>受理を求められた指紋の列</summary>
        public List<IReadOnlyList<string>> Accepted { get; } = [];

        /// <summary>確定を求められた回数</summary>
        public int Finished { get; private set; }

        /// <inheritdoc/>
        public PipelineFailure? AcceptInputs(IReadOnlyList<string> inputs)
        {
            Accepted.Add(inputs);
            return Refusal;
        }

        /// <inheritdoc/>
        public PipelineFailure? Finish()
        {
            Finished++;
            return FinishFailure;
        }

        /// <inheritdoc/>
        public void Dispose() { }
    }

    /// <summary>決めた準備の結果を返す変異一式の提供</summary>
    /// <param name="outcome">全対象の準備の結果</param>
    private sealed class Preparation(
        Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure> outcome
    ) : IMutantSource
    {
        /// <summary>対象ごとの準備の結果を決めた提供</summary>
        /// <param name="prepared">入力と同じ順の対象ごとの準備の結果</param>
        public Preparation(params Result<PreparedTarget, PipelineFailure>[] prepared)
            : this(
                Result.Succeeded<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>>(prepared)
            ) { }

        /// <inheritdoc/>
        public Task<
            Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure>
        > PrepareAsync(
            IReadOnlyList<TargetProjects> targets,
            RunLayout layout,
            ExecutionSettings execution,
            WorkerHost host,
            CancellationToken cancellation = default
        ) => Task.FromResult(outcome);
    }

    /// <summary>入力指紋を持つか持たない、生成に進まない準備済みの対象</summary>
    /// <param name="Request">対象の指定</param>
    /// <param name="Identity">再利用の同一性。入力を読めなければ不在</param>
    private sealed record Unverified(TargetProjects Request, ReuseIdentity? Identity)
        : PreparedTarget(Request, "/work/Tests.dll", "Target", Identity, null)
    {
        /// <inheritdoc/>
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
            string mutatedDirectory,
            CancellationToken cancellation
        ) => throw new NotSupportedException();
    }
}
