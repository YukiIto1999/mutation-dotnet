using Mutation.Application;
using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>
/// 順をたどる常駐 worker の一つ
/// 専用に与えた一時 directory も worker と共に片付ける対象
/// </summary>
/// <remarks>
/// 一時 directory は見張る書き込み先
/// VSTest adapter が実行の要求ごとに作る結果 directory を置かせる先は見張らない兄弟の directory
/// </remarks>
internal sealed class WalkWorker : IDisposable
{
    /// <summary>worker への接続</summary>
    private readonly WorkerClient client;

    /// <summary>worker に専用に与えた一時 directory</summary>
    private readonly DirectoryInfo scratch;

    /// <summary>直列の対照の観測</summary>
    private readonly WalkBasis basis;

    /// <summary>応答を待つ上限の決め方</summary>
    private readonly RunDeadlines deadlines;

    /// <summary>最後の不活性の実行にかかった時間</summary>
    private double controlMs;

    /// <summary>起動した worker と一時 directory の組の構築</summary>
    private WalkWorker(
        WorkerClient client,
        DirectoryInfo scratch,
        WalkBasis basis,
        RunDeadlines deadlines
    )
    {
        this.client = client;
        this.scratch = scratch;
        this.basis = basis;
        this.deadlines = deadlines;
    }

    /// <summary>この worker で変異を活性化したか</summary>
    internal bool Activated { get; private set; }

    /// <summary>worker の起動と初期化</summary>
    /// <param name="launch">worker の起動情報</param>
    /// <param name="basis">直列の対照の観測</param>
    /// <param name="deadlines">応答を待つ上限の決め方</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>初期化の済んだ worker(開けなければ不在)</returns>
    internal static async Task<WalkWorker?> OpenAsync(
        WorkerLaunchPlan launch,
        WalkBasis basis,
        RunDeadlines deadlines,
        CancellationToken cancellation
    )
    {
        var scratch = Directory.CreateTempSubdirectory("mutation-walk-");
        var temporary = scratch.CreateSubdirectory("tmp").FullName;
        var runner = scratch.CreateSubdirectory("runner").FullName;
        var environment = new Dictionary<string, string>
        {
            ["TMPDIR"] = temporary,
            ["MUTATION_WALK_WATCH"] = temporary,
            ["MUTATION_RUNNER_DIRECTORY"] = runner,
        };
        var worker = new WalkWorker(
            await WorkerClient.StartAsync(launch, environment).ConfigureAwait(false),
            scratch,
            basis,
            deadlines
        );
        var init = await worker
            .client.SendAsync(WorkerRequests.Init(launch), TimeSpan.FromMinutes(2), cancellation)
            .ConfigureAwait(false);
        if (init is { EvidenceFailure: null, Response: WorkerResponse.Opened })
        {
            return worker;
        }

        worker.Dispose();
        return null;
    }

    /// <summary>
    /// 変異を活性化しない一単位の実行
    /// 終わるはずの実行なので他の走行の負荷による遅れを見込んだ待ち
    /// </summary>
    /// <param name="position">単位のたどる順の位置</param>
    /// <param name="observe">実行の前後の状態を照合するか</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>全テストが成功した一歩か成功を確かめられない理由</returns>
    internal async Task<Result<WorkerResponse.Stepped, string>> InertAsync(
        int position,
        bool observe,
        CancellationToken cancellation
    )
    {
        var ids = basis.Ids(position);
        var limit = deadlines.For(TimeoutJudgement.ControlCeiling(Budget(position)));
        var exchange = await client
            .SendAsync(new WorkerRequest.Step(ids, Observe: observe), limit, cancellation)
            .ConfigureAwait(false);
        if (
            exchange is
            {
                EvidenceFailure: null,
                Response: WorkerResponse.Stepped { Outcome: WorkerContract.OutcomeSurvived } passed
            }
        )
        {
            controlMs = passed.Ms;
            return Result.Succeeded(passed);
        }

        return exchange switch
        {
            { EvidenceFailure: null, Response: WorkerResponse.Stepped stepped } => Result.Failed(
                $"the unmutated run of {Name(stepped.FailedTestIds.Append(ids[0]).First(ids.Contains))} failed"
            ),
            _ => Result.Failed(
                $"the unmutated run of {Name(ids[0])} gave no result: {Lost(exchange)}"
            ),
        };
    }

    /// <summary>
    /// 変異を活性化した一単位の実行
    /// 前後の状態の照合
    /// 待つ上限は同じ単位を直前に不活性で実行したときの所要時間に合わせた値
    /// </summary>
    /// <param name="position">単位のたどる順の位置</param>
    /// <param name="mutant">活性化する変異の連番</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>worker が返した一歩か応答を得られなかった理由</returns>
    internal async Task<Result<WorkerResponse.Stepped, string>> ActivatedAsync(
        int position,
        MutantId mutant,
        CancellationToken cancellation
    )
    {
        Activated = true;
        var request = new WorkerRequest.Step(
            basis.Ids(position),
            mutant.Value,
            HitLimits.For(basis.Roster, basis.Units[position]),
            Observe: true
        );
        var limit = deadlines.For(TimeoutJudgement.Rebudget(Budget(position), controlMs));
        var exchange = await client.SendAsync(request, limit, cancellation).ConfigureAwait(false);
        return exchange is { EvidenceFailure: null, Response: WorkerResponse.Stepped stepped }
            ? Result.Succeeded(stepped)
            : Result.Failed(Lost(exchange));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        client.Dispose();

        // 消せなかったものは判定に関わらないので OS の一時領域の掃除に任せる方針
        _ = TestLeftovers.TryDiscard(scratch.FullName);
    }

    /// <summary>
    /// 一単位の実行時間予算
    /// 単位に含まれるテストの基準の所要時間の和から決める予算
    /// </summary>
    private double Budget(int position) => MutantScheduler.TimeBudget(basis.CostMs(position));

    /// <summary>人が読むテストの名前</summary>
    private string Name(string id) =>
        basis.Tests.First(test => basis.Roster.Id(test.Index) == id).DisplayName;

    /// <summary>一歩の応答を得られなかった理由</summary>
    private static string Lost(WorkerExchange exchange) =>
        exchange switch
        {
            { EvidenceFailure: { } failure } => failure,
            { Overrun: Overrun.Deadline } => "the test exceeded its time budget",
            { Overrun: Overrun.Memory exceeded } => MemoryJudgement.Describe(exceeded.LimitBytes),
            { Response: WorkerResponse.Failed failed } =>
                $"the worker failed the step: {failed.Error}",
            _ => "the worker gave no answer to the step",
        };
}
