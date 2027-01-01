using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>元の名簿の発見・基準実行・変異の実行を記録する port の代役</summary>
internal sealed partial class FakePipeline
{
    /// <summary>配備済みのテスト実行体から元の名簿を発見する処理(既定は基準実行の観測の名簿)</summary>
    public Func<Result<DiscoveredRoster, PipelineFailure>>? OnDiscover { get; init; }

    /// <summary>対象の名前から基準実行の結果への対応(既定は成功)</summary>
    public Func<string, Result<BaselineProfile, PipelineFailure>>? OnObserve { get; init; }

    /// <summary>計画から実行の結果への対応(既定は計画の全変異を検出)</summary>
    public Func<IReadOnlyList<MutantPlan>, OrchestrationResult>? OnExecute { get; set; }

    /// <summary>計画と実行の制御(判定の確定を伝える先を持つもの)から実行の結果への対応(<see cref="OnExecute"/> より優先)</summary>
    public Func<
        IReadOnlyList<MutantPlan>,
        ExecutionControl,
        OrchestrationResult
    >? OnControlled { get; set; }

    /// <summary>基準実行が受けた worker 数と被覆を直列に辿るかの指定(呼び出しごとに一つ)</summary>
    public List<(int Concurrency, bool Walk)> Observations { get; } = [];

    /// <summary>基準実行と変異の実行が受けた起動情報(呼び出しごとに一つ)</summary>
    public List<WorkerLaunchPlan> Launches { get; } = [];

    /// <summary>
    /// この環境が worker を起動する host
    /// 読むたびに別の値を返すので走行が一度だけ読んで使い回すかの見分けが可能
    /// </summary>
    public WorkerHost Host => new("/host/dotnet", $"/worker-{++HostReads}/Mutation.Worker.dll");

    /// <inheritdoc />
    public Task<Result<DiscoveredRoster, PipelineFailure>> DiscoverOriginalAsync(
        WorkerLaunchPlan launch,
        CancellationToken cancellation
    ) =>
        Task.FromResult(
            OnDiscover is { } behavior
                ? behavior()
                : Result.Succeeded(new DiscoveredRoster(Baseline.Roster.Ids, 0))
        );

    /// <summary>host を読まれた回数</summary>
    public int HostReads { get; private set; }

    /// <summary>基準実行を求められた対象の名前</summary>
    public List<string> Observed { get; } = [];

    /// <summary>変異の実行を求められた計画の呼び出しごとの列</summary>
    public List<IReadOnlyList<MutantPlan>> Executed { get; } = [];

    /// <inheritdoc />
    public Task<Result<BaselineProfile, PipelineFailure>> ObserveAsync(
        WorkerLaunchPlan launch,
        int concurrency,
        VerificationMode mode,
        bool walk,
        CancellationToken cancellation
    )
    {
        Launches.Add(launch);
        Observed.Add(launch.TargetAssemblyName);
        Observations.Add((concurrency, walk));
        Result<BaselineProfile, PipelineFailure> observed = OnObserve is { } behavior
            ? behavior(launch.TargetAssemblyName)
            : Result.Succeeded(Baseline);
        return Task.FromResult(observed);
    }

    /// <inheritdoc />
    public Task<NativeTestRun> RunSuiteAsync(
        WorkerLaunchPlan launch,
        double budgetMs,
        CancellationToken cancellation
    ) => throw new NotSupportedException();

    /// <inheritdoc />
    public Task<OrchestrationResult> ExecuteAsync(
        WorkerLaunchPlan launch,
        BaselineProfile baseline,
        IReadOnlyList<MutantPlan> plans,
        int concurrency,
        bool detectionMatrix,
        Action<RunProgress> progress,
        ExecutionControl control
    )
    {
        Launches.Add(launch);
        Executed.Add(plans);
        return Task.FromResult(
            OnControlled is { } controlled
                ? controlled(plans, control)
                : (OnExecute ?? Detecting)(plans)
        );
    }

    /// <summary>計画した全変異を検出した実行の結果</summary>
    /// <param name="plans">実行する変異計画の列</param>
    /// <returns>計画の全変異の判定を持つ結果</returns>
    public static OrchestrationResult Detecting(IReadOnlyList<MutantPlan> plans) =>
        Verdicts(plans, _ => new MutantVerdict.Killed(TestName));

    /// <summary>計画ごとの判定を決めた実行の結果</summary>
    /// <param name="plans">実行する変異計画の列</param>
    /// <param name="verdict">計画から判定への対応</param>
    /// <returns>計画の全変異の判定を持つ結果</returns>
    public static OrchestrationResult Verdicts(
        IReadOnlyList<MutantPlan> plans,
        Func<MutantPlan, MutantVerdict> verdict
    ) =>
        new(
            plans.ToDictionary(plan => plan.MutantId, verdict),
            [],
            0,
            new Dictionary<MutantId, DetectionRow>()
        );
}
