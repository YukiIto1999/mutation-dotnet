using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class RunMutationTestingCheckpointFacts
{
    /// <summary>入力指紋の受理と確定の結末を決めて呼び出しを記録する再開記録</summary>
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

        /// <summary>指紋の受理の失敗(不在なら受理)</summary>
        public PipelineFailure? Refusal { get; init; }

        /// <summary>確定の失敗(不在なら確定)</summary>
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

    /// <summary>入力指紋を持つか持たないかにかかわらず生成に進まない準備済みの対象</summary>
    /// <param name="Request">対象の指定</param>
    /// <param name="Identity">再利用の同一性・確かめられなかった入力のどちらか</param>
    private sealed record Unverified(
        TargetProjects Request,
        Result<ReuseIdentity, UnverifiedInput> Identity
    ) : PreparedTarget(Request, "/work/Tests.dll", "Target", Identity, null)
    {
        /// <inheritdoc/>
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
            string mutatedDirectory,
            CancellationToken cancellation
        ) => throw new NotSupportedException();
    }
}
