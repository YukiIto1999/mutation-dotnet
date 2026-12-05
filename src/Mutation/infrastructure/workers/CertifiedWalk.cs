using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>直列の対照の順をたどる常駐 worker での証明付き共有実行</summary>
/// <remarks>
/// テストを対照の順に一件ずつ不活性で流し、未決の変異が通る位置では実行の前後の状態を照合する
/// 不活性の実行で状態が変わる位置の変異は、事前状態を揃えられないので新規 process での検査に回す
/// 変異の実行で状態が戻らなければ worker を作り直し、同じ位置まで不活性でたどり直す
/// 不活性のテストが失敗するか worker を開けなければ順をたどれないので、残りを新規 process での検査に回す
/// </remarks>
/// <param name="launch">worker の起動情報</param>
/// <param name="basis">直列の対照の観測</param>
/// <param name="ledger">変異ごとの扱いの台帳</param>
/// <param name="deadlines">応答を待つ上限の決め方</param>
/// <param name="settle">扱いが決まった変異の受け取り先</param>
internal sealed class CertifiedWalk(
    WorkerLaunchPlan launch,
    WalkBasis basis,
    WalkLedger ledger,
    RunDeadlines deadlines,
    Action<MutantPlan, WalkDecision> settle
)
{
    /// <summary>worker を作り直す回数の上限。超えたら残りを新規 process での検査に回す</summary>
    private const int RestartLimit = 32;

    /// <summary>今使っている worker</summary>
    private WorkerClient? client;

    /// <summary>今の worker に専用に与えた一時 directory</summary>
    private DirectoryInfo? scratch;

    /// <summary>worker を作り直した回数</summary>
    internal int Restarts { get; private set; }

    /// <summary>順を最後までたどる。たどれなければ偽</summary>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>最後までたどれたか</returns>
    internal async Task<bool> RunAsync(CancellationToken cancellation)
    {
        try
        {
            var position = 0;
            var resume = false;
            while (position < basis.Units.Count)
            {
                if (cancellation.IsCancellationRequested || !await ReadyAsync(position, resume, cancellation).ConfigureAwait(false))
                {
                    return false;
                }

                if (!resume && !await AdvanceAsync(position, cancellation).ConfigureAwait(false))
                {
                    return false;
                }

                resume = !await MutantsAsync(position, cancellation).ConfigureAwait(false);
                position += resume ? 0 : 1;
            }

            return true;
        }
        finally
        {
            Close();
        }
    }

    /// <summary>worker がなければ開き、再開ではこの位置まで不活性でたどり直す</summary>
    private async Task<bool> ReadyAsync(int position, bool resume, CancellationToken cancellation)
    {
        if (client is not null)
        {
            return true;
        }

        if (Restarts > RestartLimit || !await OpenAsync(cancellation).ConfigureAwait(false))
        {
            return false;
        }

        var replay = resume ? position + 1 : position;
        for (var i = 0; i < replay; i++)
        {
            if (await InertAsync(i, observe: resume && i == replay - 1, cancellation).ConfigureAwait(false) is null)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>この位置のテストを不活性で流す。未決の変異が通る位置で状態が変われば、その変異を新規 process に回す</summary>
    private async Task<bool> AdvanceAsync(int position, CancellationToken cancellation)
    {
        var pending = ledger.Pending(position);
        var stepped = await InertAsync(position, observe: pending.Count > 0, cancellation).ConfigureAwait(false);
        if (stepped is null)
        {
            return false;
        }

        if (stepped.Changes.Count > 0)
        {
            var reason = $"the covering test changed the process state: {string.Join(", ", stepped.Changes.Take(3))}";
            foreach (var plan in pending)
            {
                settle(plan, ledger.Isolate(plan.MutantId, reason));
            }
        }

        return true;
    }

    /// <summary>この位置の単位が通る未決の変異を一つずつ走らせる。worker を作り直すなら偽</summary>
    private async Task<bool> MutantsAsync(int position, CancellationToken cancellation)
    {
        var unit = basis.Units[position];
        var testIds = Ids(unit);
        foreach (var plan in ledger.Pending(position))
        {
            var request = new WorkerRequest.Step(testIds, plan.MutantId.Value, HitLimits.For(basis.Roster, unit), Observe: true);
            var exchange = await Active.SendAsync(request, Deadline(unit), cancellation).ConfigureAwait(false);
            if (cancellation.IsCancellationRequested)
            {
                return true;
            }

            if (exchange is not { EvidenceFailure: null, Response: WorkerResponse.Stepped stepped })
            {
                settle(plan, ledger.Isolate(plan.MutantId, Lost(exchange)));
                Restart();
                return false;
            }

            settle(plan, ledger.Observe(plan.MutantId, position, testIds, stepped));
            if (stepped.Changes.Count > 0)
            {
                Restart();
                return false;
            }
        }

        return true;
    }

    /// <summary>この位置の単位の不活性の実行。全テストが成功しなければ順をたどれないので不在</summary>
    private async Task<WorkerResponse.Stepped?> InertAsync(int position, bool observe, CancellationToken cancellation)
    {
        var unit = basis.Units[position];
        var exchange = await Active.SendAsync(new WorkerRequest.Step(Ids(unit), Observe: observe), Deadline(unit), cancellation)
            .ConfigureAwait(false);
        return exchange is { EvidenceFailure: null, Response: WorkerResponse.Stepped { Outcome: WorkerContract.OutcomeSurvived } stepped } ? stepped : null;
    }

    /// <summary>専用の一時 directory を与えた worker の起動と初期化</summary>
    /// <remarks>
    /// 一時 directory は見張る書き込み先にする。VSTest adapter が実行の要求ごとに作る結果 directory は、見張らない兄弟の directory に置かせる
    /// </remarks>
    private async Task<bool> OpenAsync(CancellationToken cancellation)
    {
        scratch = Directory.CreateTempSubdirectory("mutation-walk-");
        var temporary = scratch.CreateSubdirectory("tmp").FullName;
        var runner = scratch.CreateSubdirectory("runner").FullName;
        var environment = new Dictionary<string, string>
        {
            ["TMPDIR"] = temporary, ["MUTATION_WALK_WATCH"] = temporary, ["MUTATION_RUNNER_DIRECTORY"] = runner,
        };
        client = await WorkerClient.StartAsync(launch, environment).ConfigureAwait(false);
        var init = await client.SendAsync(WorkerRequests.Init(launch), TimeSpan.FromMinutes(2), cancellation).ConfigureAwait(false);
        return init is { EvidenceFailure: null, Response: WorkerResponse.Opened { SupportsStep: true } };
    }

    /// <summary>状態の戻らない worker を捨て、次の位置の前に作り直させる</summary>
    private void Restart()
    {
        Close();
        Restarts++;
    }

    /// <summary>worker と一時 directory の後始末</summary>
    private void Close()
    {
        client?.Dispose();
        client = null;
        try
        {
            scratch?.Delete(recursive: true);
        }
        catch (IOException)
        {
            // 消せない一時 file は OS の一時領域の掃除に任せる
        }

        scratch = null;
    }

    /// <summary>一単位の実行を待つ上限。単位のテストの所要時間の和から決める</summary>
    private TimeSpan Deadline(IReadOnlyList<TestIndex> unit) => deadlines.For(MutantScheduler.TimeBudget(unit.Sum(test => basis.Tests[test.Value].BaselineMs)));

    /// <summary>単位のテストの一意識別子</summary>
    private string[] Ids(IReadOnlyList<TestIndex> unit) => [.. unit.Select(basis.Roster.Id)];

    /// <summary>開いている worker。開く前に使えば状態の誤り</summary>
    private WorkerClient Active => client ?? throw new InvalidOperationException("the walk has no open worker");

    /// <summary>一歩の応答を得られなかった理由</summary>
    private static string Lost(WorkerExchange exchange) => exchange switch
    {
        { EvidenceFailure: { } failure } => failure,
        { DeadlineExpired: true } => "the covering test exceeded its time budget",
        { Response: WorkerResponse.Failed failed } => $"the worker failed the step: {failed.Error}",
        _ => "the worker gave no answer to the step",
    };
}
