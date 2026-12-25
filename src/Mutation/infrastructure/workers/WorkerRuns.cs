using Mutation.Domain;
using Mutation.Application;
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
    public async Task<Result<DiscoveredRoster, PipelineFailure>> DiscoverOriginalAsync(WorkerLaunchPlan launch, CancellationToken cancellation)
    {
        using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.TestRunner);
        var original = launch with { Original = true, MutatedDirectory = Path.GetDirectoryName(launch.TestAssemblyPath)! };
        return await BaselineExecution.DiscoverAsync(WithPipes(original, pipes), cancellation).ConfigureAwait(false);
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
        var original = launch with { MutatedDirectory = Path.GetDirectoryName(launch.TestAssemblyPath)!, Original = true };
        var control = await ObservePassingAsync(original, concurrency, attributeCoverage: false, cancellation).ConfigureAwait(false);
        if (launch.Original)
        {
            return control;
        }

        if (control.IsFailed(out var originalFailure, out var originalProfile))
        {
            return originalFailure;
        }

        var coverage = await ObservePassingAsync(launch, concurrency, mode == VerificationMode.Review, cancellation, originalProfile.Roster.Ids)
            .ConfigureAwait(false);
        if (coverage.IsFailed(out var inactiveFailure, out var inactiveProfile))
        {
            return inactiveFailure;
        }

        if (mode != VerificationMode.Strict || !walk)
        {
            return Result.Succeeded(inactiveProfile);
        }

        var observed = await BaselineExecution.ObserveWalkAsync(launch, inactiveProfile.Roster, cancellation).ConfigureAwait(false);
        return Result.Succeeded(observed.IsFailed(out var absence, out var basis)
            ? inactiveProfile with { WalkAbsence = absence.Failure }
            : inactiveProfile with { Walk = basis });
    }

    /// <summary>無変異で全テストの成功を確認できた基準観測</summary>
    /// <param name="launch">元の成果物か全変異が不活性な成果物の起動情報</param>
    /// <param name="concurrency">テストごとの被覆観測に使える worker 数</param>
    /// <param name="attributeCoverage">review の選択用にテストごとの被覆を集める指定</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <param name="originalOrder">不活性対照では元の成果物で成功した名簿の順序</param>
    /// <returns>全テストが成功した観測。不成立では理由付きの失敗</returns>
    private static async Task<Result<BaselineProfile, PipelineFailure>> ObservePassingAsync(
        WorkerLaunchPlan launch, int concurrency, bool attributeCoverage, CancellationToken cancellation,
        IReadOnlyList<string>? originalOrder = null)
    {
        var observed = await BaselineExecution.RunAsync(launch, concurrency, attributeCoverage, cancellation, originalOrder)
            .ConfigureAwait(false);
        if (observed.IsFailed(out var failure, out var baseline))
        {
            return failure;
        }

        return FailedBaseline(baseline, launch.Original) is { } reason
            ? Result.Failed<PipelineFailure>(new PipelineFailure.WorkerFailed(reason))
            : Result.Succeeded(baseline);
    }

    /// <summary>失敗の記述を添えて並べる、成功しなかったテストの件数の上限</summary>
    private const int DescribedFailures = 3;

    /// <summary>名前を並べる、成功しなかったテストの件数の上限</summary>
    private const int NamedFailures = 50;

    /// <summary>全テストが成功しなかった基準観測の、落ちたテストと失敗の記述を含む理由</summary>
    /// <param name="baseline">基準観測の結果</param>
    /// <param name="original">元の成果物の対照か。偽なら全変異が不活性な成果物の対照</param>
    /// <returns>成功しなかったテストの名前と失敗の記述。全テストが成功したときは不在</returns>
    internal static string? FailedBaseline(BaselineProfile baseline, bool original)
    {
        var failed = baseline.Tests.Where(test => !test.BaselinePassed).ToList();
        if (failed.Count == 0)
        {
            return null;
        }

        var phase = original ? "original" : "inactive";
        // 一行目だけを写す報告でも原因を追えるように、名前を一行目に並べてから、失敗の記述を続ける
        var names = string.Join(", ", failed.Take(NamedFailures).Select(test => test.DisplayName));
        var rest = failed.Count > NamedFailures ? $" (and {failed.Count - NamedFailures} more)" : "";
        var described = failed.Take(DescribedFailures).Select(test =>
            $"{baseline.Roster.Id(test.Index)} ({test.DisplayName}): {test.Failure ?? "the runner reported no failure text"}");
        return $"{phase} baseline did not pass {failed.Count} of {baseline.Tests.Count} tests: {names}{rest}\n{string.Join("\n", described)}";
    }

    /// <inheritdoc />
    public async Task<NativeTestRun> RunSuiteAsync(WorkerLaunchPlan launch, IReadOnlyList<string> ids, double budgetMs, CancellationToken cancellation)
    {
        using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.TestRunner);
        var original = WithPipes(launch, pipes) with { Original = true, MutatedDirectory = Path.GetDirectoryName(launch.TestAssemblyPath)! };
        return await BaselineExecution.RunSuiteAsync(original, ids, RunDeadlines.Standard.For(budgetMs), cancellation).ConfigureAwait(false);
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
        launch = WithPipes(launch, pipes);
        using var orchestrator = new TestingOrchestrator(launch, baseline.Roster, progress, detectionMatrix, RunDeadlines.Standard, concurrency) { Walk = baseline.Walk };
        return await orchestrator.ExecuteAsync(plans, control).ConfigureAwait(false);
    }

    /// <summary>指定のある場合だけ子 worker の起動に渡す MTP の通信先</summary>
    /// <param name="launch">ビルド結果に対応する起動条件</param>
    /// <param name="pipes">この基準観測か変異検査の間に限る通信先</param>
    /// <returns>worker の子孫まで同じ通信先を使う起動条件</returns>
    private static WorkerLaunchPlan WithPipes(WorkerLaunchPlan launch, MtpPipeDirectory? pipes) =>
        pipes is null ? launch : launch with { Host = launch.Host with { PipeEnvironment = pipes.EnvironmentEntry } };
}
