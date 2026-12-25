using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>順をたどる常駐 worker の一つ。専用に与えた一時 directory を worker と共に片付ける</summary>
/// <remarks>
/// 一時 directory は見張る書き込み先にする。VSTest adapter が実行の要求ごとに作る結果 directory は、見張らない兄弟の directory に置かせる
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

    /// <summary>起動した worker と一時 directory の組の構築</summary>
    private WalkWorker(WorkerClient client, DirectoryInfo scratch, WalkBasis basis, RunDeadlines deadlines)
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
    /// <returns>単位ごとの実行を受け付ける worker。開けなければ不在</returns>
    internal static async Task<WalkWorker?> OpenAsync(
        WorkerLaunchPlan launch, WalkBasis basis, RunDeadlines deadlines, CancellationToken cancellation)
    {
        var scratch = Directory.CreateTempSubdirectory("mutation-walk-");
        var temporary = scratch.CreateSubdirectory("tmp").FullName;
        var runner = scratch.CreateSubdirectory("runner").FullName;
        var environment = new Dictionary<string, string>
        {
            ["TMPDIR"] = temporary, ["MUTATION_WALK_WATCH"] = temporary, ["MUTATION_RUNNER_DIRECTORY"] = runner,
        };
        var worker = new WalkWorker(await WorkerClient.StartAsync(launch, environment).ConfigureAwait(false), scratch, basis, deadlines);
        var init = await worker.client.SendAsync(WorkerRequests.Init(launch), TimeSpan.FromMinutes(2), cancellation).ConfigureAwait(false);
        if (init is { EvidenceFailure: null, Response: WorkerResponse.Opened { SupportsStep: true } })
        {
            return worker;
        }

        worker.Dispose();
        return null;
    }

    /// <summary>一単位の、変異を活性化しない実行</summary>
    /// <param name="position">単位のたどる順の位置</param>
    /// <param name="observe">実行の前後の状態を照合するか</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>全テストが成功した一歩か、成功を確かめられない理由</returns>
    internal async Task<Result<WorkerResponse.Stepped, string>> InertAsync(int position, bool observe, CancellationToken cancellation)
    {
        var ids = basis.Ids(position);
        var exchange = await client.SendAsync(new WorkerRequest.Step(ids, Observe: observe), Deadline(position), cancellation).ConfigureAwait(false);
        return exchange switch
        {
            { EvidenceFailure: null, Response: WorkerResponse.Stepped { Outcome: WorkerContract.OutcomeSurvived } stepped } => Result.Succeeded(stepped),
            { EvidenceFailure: null, Response: WorkerResponse.Stepped stepped } =>
                Result.Failed($"the unmutated run of {Name(stepped.FailedTestIds.Append(ids[0]).First(ids.Contains))} failed"),
            _ => Result.Failed($"the unmutated run of {Name(ids[0])} gave no result: {Lost(exchange)}"),
        };
    }

    /// <summary>一単位の、変異を活性化した実行。前後の状態を照合する</summary>
    /// <param name="position">単位のたどる順の位置</param>
    /// <param name="mutant">活性化する変異の連番</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>worker が返した一歩か、応答を得られなかった理由</returns>
    internal async Task<Result<WorkerResponse.Stepped, string>> ActivatedAsync(int position, MutantId mutant, CancellationToken cancellation)
    {
        Activated = true;
        var request = new WorkerRequest.Step(basis.Ids(position), mutant.Value, HitLimits.For(basis.Roster, basis.Units[position]), Observe: true);
        var exchange = await client.SendAsync(request, Deadline(position), cancellation).ConfigureAwait(false);
        return exchange is { EvidenceFailure: null, Response: WorkerResponse.Stepped stepped } ? Result.Succeeded(stepped) : Result.Failed(Lost(exchange));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        client.Dispose();
        try
        {
            scratch.Delete(recursive: true);
        }
        catch (IOException)
        {
            // 消せない一時 file は OS の一時領域の掃除に任せる
        }
    }

    /// <summary>一単位の実行を待つ上限。単位のテストの所要時間の和から決める</summary>
    private TimeSpan Deadline(int position) =>
        deadlines.For(MutantScheduler.TimeBudget(basis.Units[position].Sum(test => basis.Tests[test.Value].BaselineMs)));

    /// <summary>人が読むテストの名前</summary>
    private string Name(string id) => basis.Tests.First(test => basis.Roster.Id(test.Index) == id).DisplayName;

    /// <summary>一歩の応答を得られなかった理由</summary>
    private static string Lost(WorkerExchange exchange) => exchange switch
    {
        { EvidenceFailure: { } failure } => failure,
        { DeadlineExpired: true } => "the test exceeded its time budget",
        { Response: WorkerResponse.Failed failed } => $"the worker failed the step: {failed.Error}",
        _ => "the worker gave no answer to the step",
    };
}
