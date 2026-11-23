using Mutation.Domain;
using Mutation.Application;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>worker process 群による IWorkerRuns の adapter</summary>
/// <param name="host">worker を起動する host</param>
public sealed class WorkerRuns(WorkerHost host) : IWorkerRuns
{
    /// <summary>この process の環境と配置から決めた既定の host で worker を起動する adapter</summary>
    public WorkerRuns()
        : this(DefaultWorkerHost.Resolve()) { }

    /// <inheritdoc />
    public WorkerHost Host { get; } = host;

    /// <inheritdoc />
    public async Task<Result<BaselineProfile, PipelineFailure>> ObserveAsync(
        WorkerLaunchPlan launch,
        int concurrency,
        CancellationToken cancellation
    )
    {
        var original = launch with { MutatedDirectory = Path.GetDirectoryName(launch.TestAssemblyPath)!, Original = true };
        var control = await ObservePassingAsync(original, concurrency, cancellation).ConfigureAwait(false);
        if (control.IsFailed(out var originalFailure, out var originalProfile))
        {
            return originalFailure;
        }

        var coverage = await ObservePassingAsync(launch, concurrency, cancellation, originalProfile.Roster.Ids).ConfigureAwait(false);
        if (coverage.IsFailed(out var inactiveFailure, out var inactiveProfile))
        {
            return inactiveFailure;
        }

        return Result.Succeeded(inactiveProfile);
    }

    /// <summary>無変異で全テストの成功を確認できた基準観測</summary>
    private static async Task<Result<BaselineProfile, PipelineFailure>> ObservePassingAsync(
        WorkerLaunchPlan launch, int concurrency, CancellationToken cancellation, IReadOnlyList<string>? originalOrder = null)
    {
        var observed = await BaselineExecution.RunAsync(launch, concurrency, cancellation, originalOrder).ConfigureAwait(false);
        if (observed.IsFailed(out var failure, out var baseline))
        {
            return failure;
        }

        if (baseline.Tests.FirstOrDefault(test => !test.BaselinePassed) is { } failed)
        {
            var phase = launch.Original ? "original" : "inactive";
            return Result.Failed<PipelineFailure>(new PipelineFailure.WorkerFailed(
                $"{phase} baseline did not pass: {baseline.Roster.Id(failed.Index)} ({failed.DisplayName})"));
        }

        return Result.Succeeded(baseline);
    }

    /// <inheritdoc />
    public async Task<OrchestrationResult> ExecuteAsync(
        WorkerLaunchPlan launch,
        TestRoster roster,
        IReadOnlyList<MutantPlan> plans,
        int concurrency,
        bool detectionMatrix,
        Action<RunProgress> progress,
        ExecutionControl control
    )
    {
        using var orchestrator = new TestingOrchestrator(launch, roster, progress, detectionMatrix, RunDeadlines.Standard);
        return await orchestrator.ExecuteAsync(plans, concurrency, control).ConfigureAwait(false);
    }
}
