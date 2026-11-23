using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure;
using Mutation.Infrastructure.Git;
using Mutation.Infrastructure.Msbuild;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Reports;
using Mutation.Infrastructure.Snapshot;
using Mutation.Infrastructure.Workers;
using TypeModeling.Domain;

namespace Mutation.Composition;

/// <summary>変異検査の公開 application 入口と外部依存の組み立て</summary>
public static class BuildCore
{
    /// <summary>全 adapter の配線と公開 operation の組み立て</summary>
    /// <returns>外部へ公開する変異検査の operation</returns>
    public static MutationApi Create()
    {
        var workerRuns = new WorkerRuns();
        var snapshots = new Snapshots();
        var mutantSource = new MutationSource(
            new PrepareTarget(new BinlogBuilds(), new TargetLocations()),
            new GenerateMutants(new MutationCompilation(), new ChangeSets()),
            new Fingerprints()
        );
        return new MutationApi(
            new RunMutationTesting(
                mutantSource,
                new VerifyMutants(workerRuns, snapshots),
                workerRuns,
                snapshots,
                new VerificationReports(),
                BuildReference.Create()
            ),
            new JudgeChangedLines(new RecordedReports(), new ChangedLinesFromGit())
        );
    }

    /// <summary>同じ出力先にある明示的な走行の再開記録の占有</summary>
    /// <param name="request">再開の指定を除いた実効引数</param>
    /// <param name="scoreThresholdBits">終了判定の閾値のビット列</param>
    /// <param name="resume">再開元の識別子。不在なら新しい走行</param>
    /// <returns>占有した走行の再開記録または開けなかった理由</returns>
    public static Result<IRunCheckpoint, PipelineFailure> OpenCheckpoint(RunRequest request, long scoreThresholdBits, string? resume) =>
        RunCheckpoint.Open(request, scoreThresholdBits, resume);
}
