using System.Collections.Concurrent;
using System.Globalization;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の、変異で変わる assembly を、compiler の検査器が書いた assembly に差し替えて全テストを実行する経路</summary>
/// <remarks>
/// 差し替えてよいのは、変異で変わる全ての assembly を検査器が元の build と同じ仕方で書け、配備の隣の全ての写しで元の全テストが同時に成功する場合に限る。
/// テスト出力は lane ごとに一度だけ写し、実行のたびに元の内容へ戻す。lane の数は strict の同時検査数で、テストの実行だけが並ぶ
/// </remarks>
internal static partial class SourceFallback
{
    /// <summary>差し替えに共有する道具、元の観測と置き場</summary>
    /// <param name="Engine">基準経路</param>
    /// <param name="WorkerRuns">worker の起動</param>
    /// <param name="Session">実行で共有する文脈</param>
    /// <param name="Target">準備済みの対象</param>
    /// <param name="Batch">報告の置き場の中の、この対象の単体検査の相対 path</param>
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
    /// <param name="batch">報告の置き場の中の、この対象の単体検査の相対 path</param>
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

    /// <summary>差し替えで判定できる候補の、lane ごとのテスト出力の写しでの並列の判定</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="swappable">変異と、検査器が書いた、変異で変わる全ての assembly</param>
    /// <param name="record">確定した判定の追記先</param>
    /// <returns>変異ごとの判定、根拠の報告の path、検出の行と、写しで判定できなければその理由</returns>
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
                            .UseAsync(lane =>
                                SwapOneAsync(context, lane, item.Mutant, item.Outputs)
                            )
                            .ConfigureAwait(false);
                        results[item.Mutant.Id] = judged;
                        RecordSettled(record, item.Mutant.Id, judged.Item1);
                        progress.Step();
                    }
                )
                .ConfigureAwait(false);
        }

        return (results, null);
    }

    /// <summary>元の内容のままの写しで元の全テストが成功しない理由。成功するか、取り消されたら不在</summary>
    /// <remarks>
    /// 写しは末端の directory の名前が配備とも他の写しとも違い、変異の実行は写しの数だけ並ぶ。名前に依るテストと、固定の port などを同時の実行と取り合うテストは変異が無くても失敗し、確かめずに差し替えると変異の検出に見える。
    /// 変異の実行と同じだけ並べて、全ての写しで確かめる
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

    /// <summary>一つの lane での、変異で変わる assembly の差し替え、全テストの実行、元の内容への復元と判定</summary>
    private static async Task<(MutantVerdict, string, DetectionRow?)> SwapOneAsync(
        SwapContext context,
        SwapLane lane,
        Mutant mutant,
        IReadOnlyList<CompiledAssembly> outputs
    )
    {
        var run = await RunSuiteAsync(context, lane, outputs, context.Allowance)
            .ConfigureAwait(false);
        UnjudgedCause? unmeasured = null;
        if (run.Completion is NativeTestCompletion.TimedOut or NativeTestCompletion.MemoryExceeded)
        {
            // 元の内容に戻した同じ lane で対照を測り、測れたら変異を今の機に合わせた資源でもう一度走らせる
            var limitMs = TimeoutJudgement.ControlCeiling(context.Allowance.BudgetMs);
            var control = await RunSuiteAsync(context, lane, [], new RunAllowance(limitMs, null))
                .ConfigureAwait(false);
            unmeasured = Unmeasured(context, control, limitMs);
            if (unmeasured is null)
            {
                run = await RunSuiteAsync(
                        context,
                        lane,
                        outputs,
                        context.Allowance.Remeasured(control.ElapsedMs, control.PeakBytes)
                    )
                    .ConfigureAwait(false);
            }
        }

        var verdict = ReferenceJudgement.Judge(context.Original, run, null);
        MutantVerdict judged = verdict switch
        {
            ReferenceVerdict.Killed killed => new MutantVerdict.Killed(killed.By[0].TestId)
            {
                KillerName = context.Ids.Contains(killed.By[0].TestId) ? null : killed.By[0].Name,
            },
            ReferenceVerdict.Survived => new MutantVerdict.Survived(),
            ReferenceVerdict.CompileError rejected => new MutantVerdict.CompileError(
                rejected.Detail
            ),
            ReferenceVerdict.Unjudged when unmeasured is not null => new MutantVerdict.Unjudged(
                unmeasured
            ),
            ReferenceVerdict.Unjudged when run.Completion is NativeTestCompletion.TimedOut =>
                new MutantVerdict.TimedOut(),
            ReferenceVerdict.Unjudged
                when run.Completion is NativeTestCompletion.MemoryExceeded exceeded =>
                new MutantVerdict.TimedOut(MemoryJudgement.Describe(exceeded.LimitBytes)),
            ReferenceVerdict.Unjudged when run.Completion is NativeTestCompletion.Cancelled =>
                new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()),
            ReferenceVerdict.Unjudged unknown => Unknown($"{unknown.Reason}: {unknown.Detail}"),
        };
        var output = Placement(
            context.Session,
            context.Batch,
            mutant.Id.Value.ToString(CultureInfo.InvariantCulture)
        ).Output;
        var report = context.Engine.WriteSwap(output, mutant, outputs, run, verdict);
        return (
            judged,
            report,
            run.Completion is NativeTestCompletion.Passed or NativeTestCompletion.TestsFailed
                ? Row(context, run)
                : null
        );
    }

    /// <summary>一つの lane での、assembly の差し替え、全テストの実行と、元の内容への復元</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="lane">テスト出力の写し</param>
    /// <param name="replaced">差し替える assembly。空なら元の内容のまま走らせる</param>
    /// <param name="allowance">実行に許す資源</param>
    private static async Task<NativeTestRun> RunSuiteAsync(
        SwapContext context,
        SwapLane lane,
        IReadOnlyList<CompiledAssembly> replaced,
        RunAllowance allowance
    )
    {
        var target = context.Target;
        var execution = context.Session.Request.Execution;
        var launch = new WorkerLaunchPlan(
            context.Session.Host,
            Path.Combine(lane.Output, Path.GetFileName(target.TestAssemblyPath)),
            lane.Output,
            target.TargetAssemblyName,
            lane.Results,
            SwitchAddress: null
        )
        {
            TestRunner = target.TestRunner,
            Strict = execution.Mode == VerificationMode.Strict,
            ExcludedTraits = execution.ExcludedTestTraits,
            MemoryLimitBytes = allowance.MemoryBytes,
        };
        try
        {
            lane.Put(replaced);
            return await context
                .WorkerRuns.RunSuiteAsync(launch, allowance.BudgetMs, context.Session.Cancellation)
                .ConfigureAwait(false);
        }
        finally
        {
            lane.Restore();
        }
    }

    /// <summary>対照が、今の機での所要時間を与えなかった理由。元の全テストが同じ結末で終わっていれば不在</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="control">元の内容の lane での全テストの実行</param>
    /// <param name="limitMs">対照が終わるのを待った長さ</param>
    /// <returns>終わらなければ競合、止められたら中断、それ以外で元と違えば runner の失敗</returns>
    private static UnjudgedCause? Unmeasured(
        SwapContext context,
        NativeTestRun control,
        double limitMs
    ) =>
        control.Completion switch
        {
            NativeTestCompletion.TimedOut => new UnjudgedCause.ContendedTimeout(limitMs),
            NativeTestCompletion.Cancelled => new UnjudgedCause.Interrupted(),
            _ => ReferenceJudgement.Judge(context.Original, control, context.Ids) switch
            {
                ReferenceVerdict.Survived => null,
                ReferenceVerdict.Unjudged unknown => new UnjudgedCause.RunnerFailure(
                    $"the unmutated control run failed: {unknown.Reason}: {unknown.Detail}"
                ),
                ReferenceVerdict.Killed failed => new UnjudgedCause.RunnerFailure(
                    $"the unmutated control run failed {failed.By.Count} test(s): {string.Join(", ", failed.By.Take(5).Select(test => test.Name))}"
                ),
                _ => new UnjudgedCause.RunnerFailure(
                    "the unmutated control run did not pass every test"
                ),
            },
        };

    /// <summary>元の名簿に、差し替えた実行で観測した失敗と未完了を対応させる</summary>
    private static DetectionRow Row(SwapContext context, NativeTestRun run)
    {
        var after = run.Results.ToDictionary(test => test.TestId, StringComparer.Ordinal);
        var planned = new List<TestIndex>();
        var failed = new List<TestIndex>();
        var missing = new List<TestIndex>();
        foreach (var (test, id) in context.Baseline.Tests.Zip(context.Baseline.Roster.Ids))
        {
            planned.Add(test.Index);
            switch (after.GetValueOrDefault(id)?.Outcome)
            {
                case NativeTestOutcome.Failed:
                    failed.Add(test.Index);
                    break;
                case NativeTestOutcome.Passed:
                    break;
                default:
                    missing.Add(test.Index);
                    break;
            }
        }

        return new DetectionRow(planned, failed, missing);
    }
}
