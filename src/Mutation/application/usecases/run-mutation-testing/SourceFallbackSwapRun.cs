using System.Globalization;
using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>変異で変わる assembly の差し替え・全テストの実行・元の内容への復元と判定(全て一つの lane 内)</summary>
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
            // 元の内容に戻した同じ lane での対照の測定
            // 対照を測れたら今の機に合わせた資源で変異をもう一度走らせる手順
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
        var output = Placement(
            context.Session,
            context.Batch,
            mutant.Id.Value.ToString(CultureInfo.InvariantCulture)
        ).Output;
        var report = context.Engine.WriteSwap(output, mutant, outputs, run, verdict);
        return (
            SwapVerdict(context, verdict, run, unmeasured),
            report,
            run.Completion is NativeTestCompletion.Passed or NativeTestCompletion.TestsFailed
                ? Row(context, run)
                : null
        );
    }

    /// <summary>
    /// 差し替えた実行の判定から互換判定への写像
    /// 期限か上限で止まった実行は対照を測れなければ未判定
    /// </summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="verdict">元の全テストの観測と比べた判定</param>
    /// <param name="run">差し替えた全テストの実行</param>
    /// <param name="unmeasured">対照が今の機での所要時間を与えなかった理由(与えたか測っていなければ不在)</param>
    /// <returns>互換判定</returns>
    private static MutantVerdict SwapVerdict(
        SwapContext context,
        ReferenceVerdict verdict,
        NativeTestRun run,
        UnjudgedCause? unmeasured
    ) =>
        verdict switch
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

    /// <summary>一つの lane での assembly の差し替え・全テストの実行と元の内容への復元</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="lane">テスト出力の写し</param>
    /// <param name="replaced">差し替える assembly(空なら元の内容のまま実行)</param>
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

    /// <summary>対照が今の機での所要時間を与えなかった理由(元の全テストが同じ結末で終わっていれば不在)</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="control">元の内容の lane での全テストの実行</param>
    /// <param name="limitMs">対照が終わるのを待った長さ</param>
    /// <returns>終わらなければ競合・止められたら中断・それ以外で元と違えば runner の失敗</returns>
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

    /// <summary>差し替えた実行で観測した失敗と未完了を元の名簿に対応させる処理</summary>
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
