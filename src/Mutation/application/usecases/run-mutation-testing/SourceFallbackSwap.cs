using System.Collections.Concurrent;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力のうち変異で変わる assembly を compiler の検査器が書いた assembly に差し替えて全テストを実行する経路</summary>
/// <remarks>
/// 差し替えてよいのは変異で変わる全ての assembly を検査器が元の build と同じ仕方で書けて配備の隣の全ての写しで元の全テストが同時に成功する場合だけ
/// lane ごとに一度だけ写して実行のたびに元の内容へ戻すテスト出力
/// lane の数は strict の同時検査数
/// 並ぶのはテストの実行だけ
/// </remarks>
internal static partial class SourceFallback
{
    /// <summary>差し替えに共有する道具・元の観測と置き場</summary>
    /// <param name="Engine">基準経路</param>
    /// <param name="WorkerRuns">worker の起動</param>
    /// <param name="Session">実行で共有する文脈</param>
    /// <param name="Target">準備済みの対象</param>
    /// <param name="Batch">この対象の単体検査の相対 path(報告の置き場の中での位置)</param>
    /// <param name="Baseline">元の全テストの観測</param>
    /// <param name="Ids">元の名簿の識別子</param>
    /// <param name="Original">元の全テストの観測を native 実行と同じ形にしたもの</param>
    /// <param name="Allowance">変異一件の実行に許す資源</param>
    private sealed record SwapContext(
        ReplayReference Engine,
        IWorkerRuns WorkerRuns,
        PipelineSession Session,
        PreparedTarget Target,
        string Batch,
        BaselineProfile Baseline,
        IReadOnlySet<string> Ids,
        NativeTestRun Original,
        RunAllowance Allowance
    );

    /// <summary>差し替えに共有する文脈の組み立て</summary>
    /// <param name="engine">基準経路</param>
    /// <param name="workerRuns">worker の起動</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="baseline">全件が成功した元の全テストの観測</param>
    /// <param name="batch">この対象の単体検査の相対 path(報告の置き場の中での位置)</param>
    private static SwapContext Swapping(
        ReplayReference engine,
        IWorkerRuns workerRuns,
        PipelineSession session,
        PreparedTarget target,
        BaselineProfile baseline,
        string batch
    )
    {
        var ids = baseline.Roster.Ids;
        var original = new NativeTestRun(
            new NativeTestCompletion.Passed(),
            [
                .. baseline.Tests.Select(
                    (test, i) =>
                        new NativeTestResult(
                            ids[i],
                            test.DisplayName,
                            NativeTestOutcome.Passed,
                            "Passed"
                        )
                ),
            ],
            null,
            [],
            null,
            "",
            baseline.SuiteMs
        );
        return new SwapContext(
            engine,
            workerRuns,
            session,
            target,
            batch,
            baseline,
            ids.ToHashSet(StringComparer.Ordinal),
            original,
            new RunAllowance(
                MutantScheduler.FullSuite(baseline).BudgetMs,
                MemoryJudgement.Limit(baseline.HostPeakBytes)
            )
        );
    }

    /// <summary>差し替えで判定できる候補を lane ごとのテスト出力の写しで並列に判定する処理</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="swappable">変異とその変異で変わる全ての assembly(検査器が書いたもの)</param>
    /// <param name="record">確定した判定の追記先</param>
    /// <returns>
    /// 変異ごとの判定・根拠の報告の path・検出の行
    /// 写しで判定できない場合はその理由
    /// </returns>
    private static async Task<(
        IReadOnlyDictionary<
            MutantId,
            (MutantVerdict Verdict, string Report, DetectionRow? Row)
        > Judged,
        string? Absence
    )> SwapAsync(
        SwapContext context,
        (Mutant Mutant, IReadOnlyList<CompiledAssembly> Outputs)[] swappable,
        Action<MutantId, MutantVerdict> record
    )
    {
        var session = context.Session;
        var results = new ConcurrentDictionary<MutantId, (MutantVerdict, string, DetectionRow?)>();
        SwapLanes lanes;
        try
        {
            lanes = new SwapLanes(
                Path.GetDirectoryName(context.Target.TestAssemblyPath)!,
                Path.Combine(session.Layout.WorkDirectory, "swap", Guid.NewGuid().ToString("N")),
                Math.Min(session.Request.Execution.StrictConcurrency, swappable.Length)
            );
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (results, $"配備済みのテスト出力の隣に写しを作れない: {exception.Message}");
        }

        using (lanes)
        {
            var displacements = await lanes
                .EachAsync(lane => DisplacedAsync(context, lane))
                .ConfigureAwait(false);
            if (
                displacements.FirstOrDefault(displacement => displacement is not null) is
                { } displaced
            )
            {
                return (results, displaced);
            }

            await JudgeOnLanesAsync(context, lanes, swappable, results, record)
                .ConfigureAwait(false);
        }

        return (results, null);
    }

    /// <summary>元の全テストが成功すると確かめた lane での候補の並列判定(取り消し後の候補は判定の対象外)</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="lanes">元の全テストが全ての写しで成功したテスト出力の写し</param>
    /// <param name="swappable">変異とその変異で変わる全ての assembly(検査器が書いたもの)</param>
    /// <param name="results">変異ごとの判定・根拠の報告の path・検出の行の書き込み先</param>
    /// <param name="record">確定した判定の追記先</param>
    private static async Task JudgeOnLanesAsync(
        SwapContext context,
        SwapLanes lanes,
        (Mutant Mutant, IReadOnlyList<CompiledAssembly> Outputs)[] swappable,
        ConcurrentDictionary<MutantId, (MutantVerdict, string, DetectionRow?)> results,
        Action<MutantId, MutantVerdict> record
    )
    {
        var session = context.Session;
        var progress = new StageProgress(
            session,
            swappable.Length,
            (done, total) => new RunProgress.SourceSwapped(done, total)
        );
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = lanes.Count,
            CancellationToken = CancellationToken.None,
        };
        await Parallel
            .ForEachAsync(
                swappable,
                options,
                async (item, _) =>
                {
                    if (session.Cancellation.IsCancellationRequested)
                    {
                        return;
                    }

                    var judged = await lanes
                        .UseAsync(lane => SwapOneAsync(context, lane, item.Mutant, item.Outputs))
                        .ConfigureAwait(false);
                    results[item.Mutant.Id] = judged;
                    RecordSettled(record, item.Mutant.Id, judged.Item1);
                    progress.Step();
                }
            )
            .ConfigureAwait(false);
    }

    /// <summary>元の内容のままの写しで元の全テストが成功しない理由(成功するか取り消されたら不在)</summary>
    /// <remarks>
    /// 写しの末端の directory の名前は配備とも他の写しとも違う名前
    /// 写しの数だけ並ぶ変異の実行
    /// 名前に依るテストと固定の port などを同時の実行と取り合うテストは変異が無くても失敗
    /// 確かめずに差し替えると変異の検出に見えるのはこれらのテストの失敗
    /// 変異の実行と同じだけ並べて全ての写しで行う確認
    /// </remarks>
    private static async Task<string?> DisplacedAsync(SwapContext context, SwapLane lane)
    {
        var limitMs = TimeoutJudgement.ControlCeiling(context.Allowance.BudgetMs);
        var control = await RunSuiteAsync(context, lane, [], new RunAllowance(limitMs, null))
            .ConfigureAwait(false);
        return Unmeasured(context, control, limitMs) switch
        {
            null or UnjudgedCause.Interrupted => null,
            UnjudgedCause.RunnerFailure failure =>
                $"配備済みのテスト出力の写しで元の全テストが成功しない: {failure.Detail}",
            _ => "配備済みのテスト出力の写しで元の全テストが期限までに終わらない",
        };
    }
}
