using Mutation.Domain;
using System.Diagnostics;
using System.Globalization;

using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>環境変数で事前活性化した新規 process での変異一件の検査</summary>
/// <remarks>
/// 新規 process には probe 上限を課さない。上限は共有 host で無限走行を早く打ち切るための推定で、新規 process では期限と対照の実行が時間切れを決める
/// 判定は要求したテストの識別子の観測で裏付ける。裏付けの規則は RunEvidence が持つ。検出行列を求めない run は最初の失敗で打ち切る。対照の run は全テストの結果を求める
/// テスト実行体の内部並列を考慮した隔離 process の同時起動上限は二つ
/// </remarks>
/// <param name="launch">worker の起動情報</param>
/// <param name="roster">連番順のテストの名簿</param>
/// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
/// <param name="deadlines">run 応答を待つ上限の決め方</param>
public sealed partial class IsolationRuns(
    WorkerLaunchPlan launch,
    TestRoster roster,
    bool detectionMatrix,
    RunDeadlines deadlines
) : IDisposable
{
    // 隔離 process はテスト実行体が内部で全並列に走るため、lane 数のまま重ねると CPU を奪い合う
    private const int ConcurrentIsolations = 2;

    /// <summary>どの変異にも当たらない連番。活性化する変異のない対照の run が指す</summary>
    private const int NoMutant = -1;

    /// <summary>probe 上限を課さないことを切替クラスへ伝える値。既に設定された環境変数も上書きする</summary>
    private static readonly string Unlimited = long.MaxValue.ToString(CultureInfo.InvariantCulture);

    /// <summary>隔離実行の同時本数の絞り</summary>
    private readonly SemaphoreSlim gate = new(ConcurrentIsolations, ConcurrentIsolations);

    /// <summary>実測したメモリによる起動の待たせ</summary>
    private readonly MemoryAdmission admission = new(HostMemory.AvailableBytes, HostMemory.TreeResidentBytes, launch.CompletedHostPeakBytes);

    /// <summary>一計画の隔離実行。同時実行は絞られる形</summary>
    /// <remarks>取り消しを受けたら、待っていた実行には取りかからず、実行中の process は止める。その結果は採らない</remarks>
    /// <param name="plan">実行する変異計画</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>確定結果と実行の記録</returns>
    public async Task<IsolationOutcome> RunAsync(MutantPlan plan, CancellationToken cancellation)
    {
        var (order, budget) = plan.Execution.IsolatedSlice;
        var request = Request(plan.MutantId.Value, order, detectionMatrix);
        var attempt = await AttemptAsync(request, budget, cancellation).ConfigureAwait(false);
        return attempt is null
            ? new IsolationOutcome(new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()), 0, 0, Row(order, null))
            : Outcome(plan, attempt, order, request.TestIds);
    }

    /// <summary>変異のない同じテスト列を新規 process で走らせる対照の実行。今の機が予算に収まるかを測る</summary>
    /// <remarks>
    /// 途中で打ち切らず全テストを走らせ、所要時間を実行全体の長さにする
    /// 要求した全テストがちょうど一度ずつ成功したときだけ所要時間を採る。失敗や欠落のある対照は遅れの測定にならないので runner の失敗にする
    /// </remarks>
    /// <param name="plan">対照にする変異計画。その隔離側のテスト列と予算を使う</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>実行の所要時間。応答が無ければ不在</returns>
    public async Task<ControlRun> ControlAsync(MutantPlan plan, CancellationToken cancellation)
    {
        var (order, budget) = plan.Execution.IsolatedSlice;
        var request = Request(NoMutant, order, allFailures: true);
        var attempt = await AttemptAsync(request, budget, cancellation).ConfigureAwait(false);
        var failure = ControlFailure(attempt, request.TestIds);
        var passed = failure is null && attempt?.Exchange is { DeadlineExpired: false, Response: WorkerResponse.RunCompleted };
        return new ControlRun(passed ? attempt!.RunMs : null, attempt?.TotalMs ?? 0, failure)
        {
            EvidenceFailed = attempt?.Exchange.EvidenceFailure is not null,
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        gate.Dispose();
        admission.Dispose();
    }

    /// <summary>同時本数の絞りとメモリの入場を待ってからの、新規 worker での一巡。取り消しで待ちを抜けたら不在</summary>
    private async Task<Attempt?> AttemptAsync(WorkerRequest.Run request, double budgetMs, CancellationToken cancellation)
    {
        try
        {
            await gate.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            if (!await admission.EnterAsync(cancellation).ConfigureAwait(false))
            {
                return null;
            }

            try
            {
                return await StartAndRunAsync(request, budgetMs, cancellation).ConfigureAwait(false);
            }
            finally
            {
                admission.Exit();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>新規 worker の起動から run の応答までの一巡</summary>
    private async Task<Attempt> StartAndRunAsync(WorkerRequest.Run request, double budgetMs, CancellationToken cancellation)
    {
        var total = Stopwatch.StartNew();
        var environment = new Dictionary<string, string>
        {
            [InjectionContract.ActiveEnvironmentVariable] = request.MutantId.ToString(CultureInfo.InvariantCulture),
            [InjectionContract.HitLimitEnvironmentVariable] = Unlimited,
            [InjectionContract.CoverageEnvironmentVariable] = "0",
        };
        using var client = await WorkerClient.StartAsync(launch, environment).ConfigureAwait(false);
        using var sampling = admission.Sample(client.ProcessId);
        var init = await client.SendAsync(WorkerRequests.Init(launch), TimeSpan.FromMinutes(2), cancellation).ConfigureAwait(false);
        if (init.Response is not WorkerResponse.Opened)
        {
            return new Attempt(init, false, total.Elapsed.TotalMilliseconds, 0, VerdictInterpretation.InitFailure(init));
        }
        if (launch.Strict && detectionMatrix && request is { RequireFullRoster: true, AllFailures: true, MutantId: >= 0 }
            && init.Response is WorkerResponse.Opened { SupportsUnfilteredRoster: true })
        {
            request = request with { MatrixRunId = Guid.NewGuid() };
        }

        var run = Stopwatch.StartNew();
        var exchange = await client.SendAsync(request, deadlines.For(budgetMs), cancellation).ConfigureAwait(false);
        var runMs = run.Elapsed.TotalMilliseconds;
        if (exchange.Response is WorkerResponse.RunCompleted)
        {
            admission.Ran(client.ProcessId);
        }

        return new Attempt(exchange, client.HasExited, total.Elapsed.TotalMilliseconds, runMs, null);
    }

    /// <summary>一巡の結果からの確定結果と実行の記録</summary>
    private IsolationOutcome Outcome(
        MutantPlan plan,
        Attempt attempt,
        IReadOnlyList<TestIndex> order,
        IReadOnlyList<string> requested
    )
    {
        if (attempt.InitFailure is { } initFailure)
        {
            return new IsolationOutcome(new MutantVerdict.Unjudged(initFailure), 0, attempt.TotalMs, Row(order, null))
            {
                EvidenceFailed = attempt.Exchange.EvidenceFailure is not null,
            };
        }

        var exchange = attempt.Exchange;

        var executed = exchange.Response is WorkerResponse.RunCompleted completed
            ? completed.ExecutedTests ?? completed.CompletedTestIds?.Count ?? 0
            : exchange.Interrupted?.Count ?? 0;
        var verdict = RunEvidence.Judge(exchange, attempt.WorkerExited, new RunExpectation(requested, detectionMatrix, plan.NoCoverageIfUnreached));
        return new IsolationOutcome(
            verdict,
            executed,
            attempt.TotalMs,
            exchange.Interrupted?.Row(order, roster) ?? Row(order, verdict is MutantVerdict.Unjudged ? null : exchange.Response),
            exchange.DeadlineExpired
        )
        {
            EvidenceFailed = exchange.EvidenceFailure is not null,
        };
    }

    /// <summary>全件を要求したときは変異をロードした後の追加のテストも見逃さない指示の構築</summary>
    private WorkerRequest.Run Request(int mutantId, IReadOnlyList<TestIndex> order, bool allFailures) =>
        new(mutantId, order.Select(roster.Id).ToArray(), AllFailures: allFailures)
        {
            RequireFullRoster = order.Count == roster.Ids.Count,
        };

    /// <summary>検出行列を求める実行での run の応答からの行</summary>
    private DetectionRow? Row(IReadOnlyList<TestIndex> order, WorkerResponse? response) =>
        detectionMatrix ? DetectionRows.From(order, roster, response) : null;
}
