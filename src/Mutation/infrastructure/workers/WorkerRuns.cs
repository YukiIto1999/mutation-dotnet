using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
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
    public async Task<Result<DiscoveredRoster, PipelineFailure>> DiscoverOriginalAsync(
        WorkerLaunchPlan launch,
        CancellationToken cancellation
    )
    {
        using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.TestRunner);
        return await BaselineExecution
            .DiscoverAsync(Deployed(WithPipes(launch, pipes)), cancellation)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Result<BaselineProfile, PipelineFailure>> ObserveAsync(
        WorkerLaunchPlan launch,
        int concurrency,
        VerificationMode mode,
        bool walk,
        CancellationToken cancellation
    )
    {
        using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.TestRunner);
        launch = WithPipes(launch, pipes);
        var control = await BaselineExecution
            .RunAsync(Deployed(launch), concurrency, attributeCoverage: false, cancellation)
            .ConfigureAwait(false);
        if (launch.Original)
        {
            return control;
        }

        if (control.IsFailed(out var originalFailure, out var originalProfile))
        {
            return originalFailure;
        }

        var coverage = await BaselineExecution
            .RunAsync(
                launch,
                concurrency,
                mode == VerificationMode.Review,
                cancellation,
                originalProfile.Roster.Ids
            )
            .ConfigureAwait(false);
        if (coverage.IsFailed(out var inactiveFailure, out var inactiveProfile))
        {
            return inactiveFailure;
        }

        var profile = inactiveProfile with
        {
            HostPeakBytes = MemoryJudgement.Peak(
                originalProfile.HostPeakBytes,
                inactiveProfile.HostPeakBytes
            ),
        };
        if (mode != VerificationMode.Strict || !walk)
        {
            return Result.Succeeded(profile);
        }

        var observed = await BaselineExecution
            .ObserveWalkAsync(launch, profile, cancellation)
            .ConfigureAwait(false);
        return Result.Succeeded(
            observed.IsFailed(out var absence, out var basis)
                ? profile with
                {
                    WalkAbsence = absence.Failure,
                }
                : profile with
                {
                    Walk = basis,
                }
        );
    }

    /// <inheritdoc />
    public async Task<NativeTestRun> RunSuiteAsync(
        WorkerLaunchPlan launch,
        double budgetMs,
        CancellationToken cancellation
    )
    {
        using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.TestRunner);
        return await BaselineExecution
            .RunSuiteAsync(
                Deployed(WithPipes(launch, pipes)),
                RunDeadlines.Standard.For(budgetMs),
                cancellation
            )
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OrchestrationResult> ExecuteAsync(
        WorkerLaunchPlan launch,
        BaselineProfile baseline,
        IReadOnlyList<MutantPlan> plans,
        int concurrency,
        bool detectionMatrix,
        Action<RunProgress> progress,
        ExecutionControl control
    )
    {
        using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.TestRunner);
        launch = WithPipes(launch, pipes) with
        {
            MemoryLimitBytes = MemoryJudgement.Limit(baseline.HostPeakBytes),
        };
        using var orchestrator = new TestingOrchestrator(
            launch,
            baseline.Roster,
            progress,
            detectionMatrix,
            RunDeadlines.Standard,
            concurrency,
            new MemoryAdmission(baseline.HostPeakBytes)
        )
        {
            Walk = baseline.Walk,
        };
        return await orchestrator.ExecuteAsync(plans, control).ConfigureAwait(false);
    }

    /// <summary>指定のある場合だけ子 worker の起動に渡す MTP の通信先</summary>
    /// <param name="launch">ビルド結果に対応する起動条件</param>
    /// <param name="pipes">この基準観測か変異検査の間に限る通信先</param>
    /// <returns>worker の子孫まで同じ通信先を使う起動条件</returns>
    private static WorkerLaunchPlan WithPipes(WorkerLaunchPlan launch, MtpPipeDirectory? pipes) =>
        pipes is null
            ? launch
            : launch with
            {
                Host = launch.Host with { PipeEnvironment = pipes.EnvironmentEntry },
            };

    /// <summary>ビルドが配置した元の成果物をそのまま動かす対照の起動条件</summary>
    /// <param name="launch">変異 assembly を指す起動条件</param>
    /// <returns>切替コードを持たない成果物を指す起動条件</returns>
    private static WorkerLaunchPlan Deployed(WorkerLaunchPlan launch) =>
        launch with
        {
            SwitchAddress = null,
            MutatedDirectory = Path.GetDirectoryName(launch.TestAssemblyPath)!,
        };
}
