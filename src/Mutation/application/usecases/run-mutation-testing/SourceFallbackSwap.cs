using System.Collections.Concurrent;
using System.Globalization;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の、変異で変わる assembly を、compiler の検査器が書いた assembly に差し替えて全テストを実行する経路</summary>
/// <remarks>
/// 差し替えてよいのは、変異で変わる全ての assembly を検査器が元の build と同じ仕方で書けた場合に限る。
/// テスト出力は lane ごとに一度だけ写し、実行のたびに元の内容へ戻す。lane の数は strict の同時検査数で、テストの実行だけが並ぶ
/// </remarks>
internal static partial class SourceFallback
{
    /// <summary>差し替えに共有する元の観測と置き場</summary>
    /// <param name="TestOutput">配備済みのテスト出力の directory</param>
    /// <param name="Baseline">元の全テストの観測</param>
    /// <param name="Ids">元で成功したテストの名簿の識別子</param>
    /// <param name="Original">元の成功したテストの native 実行と同じ形の観測</param>
    /// <param name="BudgetMs">変異一件の実行時間予算</param>
    private sealed record SwapContext(string TestOutput, BaselineProfile Baseline, IReadOnlySet<string> Ids, NativeTestRun Original, double BudgetMs);

    /// <summary>この対象の候補を差し替えで判定できるなら、その文脈</summary>
    /// <param name="target">準備済みの対象</param>
    /// <param name="baseline">観測済みの元の全テスト。無ければ差し替えない</param>
    /// <returns>差し替えの文脈か、差し替えられなければその理由</returns>
    private static (SwapContext? Context, string? Absence) SwapReady(PreparedTarget target, BaselineProfile? baseline)
    {
        if (baseline is null)
        {
            return (null, "元の全テストの観測が無い");
        }
        if (baseline.Tests.Any(test => !test.BaselinePassed))
        {
            return (null, "元で失敗するテストがある");
        }

        var ids = baseline.Roster.Ids;
        var original = new NativeTestRun(
            new NativeTestCompletion.Passed(),
            [.. baseline.Tests.Select((test, i) => new NativeTestResult(ids[i], test.DisplayName, NativeTestOutcome.Passed, "Passed"))],
            null, [], null, "", baseline.SuiteMs
        );
        return (new SwapContext(Path.GetDirectoryName(target.TestAssemblyPath)!, baseline, ids.ToHashSet(StringComparer.Ordinal), original,
            MutantScheduler.PassingSuite(baseline).BudgetMs), null);
    }

    /// <summary>差し替えで判定できる候補の、lane ごとのテスト出力の写しでの並列の判定</summary>
    /// <param name="engine">基準経路</param>
    /// <param name="workerRuns">worker の起動</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="swappable">変異と、検査器が書いた、変異で変わる全ての assembly</param>
    /// <param name="batch">報告の置き場の中の、この対象の単体検査の相対 path</param>
    /// <returns>変異ごとの判定、根拠の報告の path、検出の行</returns>
    private static async Task<IReadOnlyDictionary<MutantId, (MutantVerdict Verdict, string Report, DetectionRow? Row)>> SwapAsync(
        ReplayReference engine, IWorkerRuns workerRuns, PipelineSession session, PreparedTarget target, SwapContext context,
        (Mutant Mutant, IReadOnlyList<CompiledAssembly> Outputs)[] swappable, string batch)
    {
        var results = new ConcurrentDictionary<MutantId, (MutantVerdict, string, DetectionRow?)>();
        var progress = new StageProgress(session, swappable.Length, (done, total) => new RunProgress.SourceSwapped(done, total));
        var root = Path.Combine(session.Layout.WorkDirectory, "swap", Guid.NewGuid().ToString("N"));
        var lanes = new ConcurrentBag<SwapLane>();
        try
        {
            for (var lane = 0; lane < Math.Min(session.Request.Execution.StrictConcurrency, swappable.Length); lane++)
            {
                lanes.Add(new SwapLane(context.TestOutput, Path.Combine(root, lane.ToString(CultureInfo.InvariantCulture))));
            }

            var options = new ParallelOptions { MaxDegreeOfParallelism = lanes.Count, CancellationToken = CancellationToken.None };
            await Parallel.ForEachAsync(swappable, options, async (item, _) =>
            {
                if (session.Cancellation.IsCancellationRequested || !lanes.TryTake(out var lane))
                {
                    return;
                }

                try
                {
                    results[item.Mutant.Id] = await SwapOneAsync(engine, workerRuns, session, target, context, lane, item.Mutant, item.Outputs, batch)
                        .ConfigureAwait(false);
                    progress.Step();
                }
                finally
                {
                    lanes.Add(lane);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }

        return results.ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    /// <summary>一つの lane での、変異で変わる assembly の差し替え、全テストの実行、元の内容への復元と判定</summary>
    private static async Task<(MutantVerdict, string, DetectionRow?)> SwapOneAsync(
        ReplayReference engine, IWorkerRuns workerRuns, PipelineSession session, PreparedTarget target, SwapContext context,
        SwapLane lane, Mutant mutant, IReadOnlyList<CompiledAssembly> outputs, string batch)
    {
        var launch = new WorkerLaunchPlan(session.Host, Path.Combine(lane.Output, Path.GetFileName(target.TestAssemblyPath)), lane.Output, target.TargetAssemblyName,
            lane.Results, Original: true)
        {
            TestRunner = target.TestRunner, Strict = session.Request.Execution.Mode == VerificationMode.Strict,
            ExcludedTraits = session.Request.Execution.ExcludedTestTraits,
        };
        var run = await RunSuiteAsync(outputs, context.BudgetMs).ConfigureAwait(false);
        UnjudgedCause? unmeasured = null;
        if (run.Completion is NativeTestCompletion.TimedOut)
        {
            // 元の内容に戻した同じ lane で対照を測り、測れたら変異を今の機に合わせた予算でもう一度走らせる
            var limitMs = TimeoutJudgement.ControlCeiling(context.BudgetMs);
            var control = await RunSuiteAsync([], limitMs).ConfigureAwait(false);
            unmeasured = Unmeasured(context, control, limitMs);
            if (unmeasured is null)
            {
                run = await RunSuiteAsync(outputs, TimeoutJudgement.Rebudget(context.BudgetMs, control.ElapsedMs)).ConfigureAwait(false);
            }
        }

        var verdict = ReferenceJudgement.Judge(context.Original, run, null);
        MutantVerdict judged = verdict switch
        {
            ReferenceVerdict.Killed { By: [var by, ..] } => new MutantVerdict.Killed(by.TestId) { KillerName = context.Ids.Contains(by.TestId) ? null : by.Name },
            ReferenceVerdict.Killed => Unknown("検出したテストの記録が無い"),
            ReferenceVerdict.Survived => new MutantVerdict.Survived(),
            ReferenceVerdict.CompileError rejected => new MutantVerdict.CompileError(rejected.Detail),
            ReferenceVerdict.Unjudged when unmeasured is not null => new MutantVerdict.Unjudged(unmeasured),
            ReferenceVerdict.Unjudged when run.Completion is NativeTestCompletion.TimedOut => new MutantVerdict.TimedOut(),
            ReferenceVerdict.Unjudged when run.Completion is NativeTestCompletion.Cancelled => new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()),
            ReferenceVerdict.Unjudged unknown => Unknown($"{unknown.Reason}: {unknown.Detail}"),
        };
        var report = engine.WriteSwap(Placement(session, batch, mutant.Id.Value.ToString(CultureInfo.InvariantCulture)).Output, mutant, outputs, run, verdict);
        return (judged, report, run.Completion is NativeTestCompletion.Passed or NativeTestCompletion.TestsFailed ? Row(context, run) : null);

        async Task<NativeTestRun> RunSuiteAsync(IReadOnlyList<CompiledAssembly> replaced, double budgetMs)
        {
            try
            {
                lane.Put(replaced);
                return await workerRuns.RunSuiteAsync(launch, budgetMs, session.Cancellation).ConfigureAwait(false);
            }
            finally
            {
                lane.Restore();
            }
        }
    }

    /// <summary>期限切れの後の対照が、今の機での所要時間を与えなかった理由。元の全テストが同じ結末で終わっていれば不在</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="control">元の内容に戻した同じ lane での全テストの実行</param>
    /// <param name="limitMs">対照が終わるのを待った長さ</param>
    /// <returns>終わらなければ競合、止められたら中断、それ以外で元と違えば runner の失敗</returns>
    private static UnjudgedCause? Unmeasured(SwapContext context, NativeTestRun control, double limitMs) =>
        control.Completion switch
        {
            NativeTestCompletion.TimedOut => new UnjudgedCause.ContendedTimeout(limitMs),
            NativeTestCompletion.Cancelled => new UnjudgedCause.Interrupted(),
            _ => ReferenceJudgement.Judge(context.Original, control, context.Ids) switch
            {
                ReferenceVerdict.Survived => null,
                ReferenceVerdict.Unjudged unknown => new UnjudgedCause.RunnerFailure($"the unmutated control run failed: {unknown.Reason}: {unknown.Detail}"),
                ReferenceVerdict.Killed failed => new UnjudgedCause.RunnerFailure(
                    $"the unmutated control run failed {failed.By.Count} test(s): {string.Join(", ", failed.By.Take(5).Select(test => test.Name))}"),
                _ => new UnjudgedCause.RunnerFailure("the unmutated control run did not pass every test"),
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
                case NativeTestOutcome.Failed: failed.Add(test.Index); break;
                case NativeTestOutcome.Passed: break;
                default: missing.Add(test.Index); break;
            }
        }

        return new DetectionRow(planned, failed, missing);
    }
}
