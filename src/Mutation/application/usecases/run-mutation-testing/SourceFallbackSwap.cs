using System.Collections.Concurrent;
using System.Globalization;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の対象 assembly を、compiler の検査器が書いた変異の assembly に差し替えて全テストを実行する経路</summary>
/// <remarks>
/// 差し替えてよいのは、binlog で csc の後に obj の assembly を書き換え得る task が見つからず、
/// 検査器が書いた assembly の参照用の形 (public な面) が元と同じで、テストの build を作り直す必要がない場合に限る。
/// テスト出力は lane ごとに一度だけ写し、変異ごとに対象 assembly と pdb を書いてから元の bytes に戻す。lane の数は strict の同時検査数で、テストの実行だけが並ぶ
/// </remarks>
internal static partial class SourceFallback
{
    /// <summary>差し替えに共有する元の観測と置き場</summary>
    /// <param name="TestOutput">配備済みのテスト出力の directory</param>
    /// <param name="AssemblyName">対象 assembly の file 名</param>
    /// <param name="Baseline">元の全テストの観測</param>
    /// <param name="Ids">元で成功したテストの名簿の識別子。実行の順</param>
    /// <param name="Original">元の成功したテストの native 実行と同じ形の観測</param>
    /// <param name="BudgetMs">変異一件の実行時間予算</param>
    private sealed record SwapContext(string TestOutput, string AssemblyName, BaselineProfile Baseline, string[] Ids, NativeTestRun Original, double BudgetMs);

    /// <summary>この対象の候補を差し替えで判定できるなら、その文脈</summary>
    /// <param name="engine">基準経路</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="baseline">観測済みの元の全テスト。無ければ差し替えない</param>
    /// <returns>差し替えの文脈か、差し替えられなければその理由</returns>
    private static (SwapContext? Context, string? Absence) SwapReady(ReplayReference engine, PreparedTarget target, BaselineProfile? baseline)
    {
        if (baseline is null)
        {
            return (null, "元の全テストの観測が無い");
        }
        if (target is not { SubjectBinlog: { } binlog, Subject: { } sut })
        {
            return (null, "対象を compile した csc の記録が無い");
        }
        if (baseline.Tests.Any(test => !test.BaselinePassed))
        {
            return (null, "元で失敗するテストがある");
        }

        // 配備済みの対象 assembly が csc の出力と同じ bytes であることは、対象の準備が確かめている
        if (engine.AssemblyRewrite(binlog, sut) is { } rewrite)
        {
            return (null, rewrite);
        }

        var output = Path.GetDirectoryName(target.TestAssemblyPath)!;
        var name = target.TargetAssemblyName + ".dll";

        var ids = baseline.Roster.Ids.ToArray();
        var original = new NativeTestRun(
            new NativeTestCompletion.Passed(),
            [.. baseline.Tests.Select((test, i) => new NativeTestResult(ids[i], test.DisplayName, NativeTestOutcome.Passed, "Passed"))],
            null, [], null, "", baseline.SuiteMs
        );
        return (new SwapContext(output, name, baseline, ids, original, MutantScheduler.PassingSuite(baseline).BudgetMs), null);
    }

    /// <summary>差し替えで判定できる候補の、lane ごとのテスト出力の写しでの並列の判定</summary>
    /// <param name="engine">基準経路</param>
    /// <param name="workerRuns">worker の起動</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="swappable">変異と検査器が書いた assembly</param>
    /// <param name="batch">報告の置き場の中の、この対象の単体検査の相対 path</param>
    /// <returns>変異ごとの判定、根拠の報告の path、検出の行</returns>
    private static async Task<IReadOnlyDictionary<MutantId, (MutantVerdict Verdict, string Report, DetectionRow? Row)>> SwapAsync(
        ReplayReference engine, IWorkerRuns workerRuns, PipelineSession session, PreparedTarget target, SwapContext context,
        (Mutant Mutant, CompiledAssembly Assembly)[] swappable, string batch)
    {
        var results = new ConcurrentDictionary<MutantId, (MutantVerdict, string, DetectionRow?)>();
        var progress = new StageProgress(session, swappable.Length, (done, total) => new RunProgress.SourceSwapped(done, total));
        var root = Path.Combine(session.Layout.WorkDirectory, "swap", Guid.NewGuid().ToString("N"));
        var lanes = new ConcurrentBag<string>();
        try
        {
            for (var lane = 0; lane < Math.Min(session.Request.Execution.StrictConcurrency, swappable.Length); lane++)
            {
                var directory = Path.Combine(root, lane.ToString(CultureInfo.InvariantCulture));
                CopyDirectory(context.TestOutput, directory);
                lanes.Add(directory);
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
                    results[item.Mutant.Id] = await SwapOneAsync(engine, workerRuns, session, target, context, lane, item.Mutant, item.Assembly, batch)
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

    /// <summary>一つの lane での、変異の assembly への差し替え、全テストの実行、元の bytes への復元と判定</summary>
    private static async Task<(MutantVerdict, string, DetectionRow?)> SwapOneAsync(
        ReplayReference engine, IWorkerRuns workerRuns, PipelineSession session, PreparedTarget target, SwapContext context,
        string lane, Mutant mutant, CompiledAssembly assembly, string batch)
    {
        var deployed = Path.Combine(lane, context.AssemblyName);
        var symbols = Path.ChangeExtension(deployed, ".pdb");
        var launch = new WorkerLaunchPlan(session.Host, Path.Combine(lane, Path.GetFileName(target.TestAssemblyPath)), lane, target.TargetAssemblyName,
            Path.Combine(lane, "results"), Original: true)
        {
            TestRunner = target.TestRunner, Strict = session.Request.Execution.Mode == VerificationMode.Strict,
            ExcludedTraits = session.Request.Execution.ExcludedTestTraits,
        };
        var run = await MutatedAsync(context.BudgetMs).ConfigureAwait(false);
        UnjudgedCause? unmeasured = null;
        if (run.Completion is NativeTestCompletion.TimedOut)
        {
            // Revert が元の bytes に戻した同じ lane で対照を測り、測れたら変異を今の機に合わせた予算でもう一度走らせる
            var limitMs = TimeoutJudgement.ControlCeiling(context.BudgetMs);
            var control = await workerRuns.RunSuiteAsync(launch, context.Ids, limitMs, session.Cancellation).ConfigureAwait(false);
            unmeasured = Unmeasured(context, control, limitMs);
            if (unmeasured is null)
            {
                run = await MutatedAsync(TimeoutJudgement.Rebudget(context.BudgetMs, control.ElapsedMs)).ConfigureAwait(false);
            }
        }

        var verdict = ReferenceJudgement.Judge(context.Original, run, null);
        MutantVerdict judged = verdict switch
        {
            ReferenceVerdict.Killed killed => new MutantVerdict.Killed(context.Baseline.Tests[Array.IndexOf(context.Ids, killed.By[0].TestId)].Id!),
            ReferenceVerdict.Survived => new MutantVerdict.Survived(),
            ReferenceVerdict.CompileError rejected => new MutantVerdict.CompileError(rejected.Detail),
            ReferenceVerdict.Unjudged when unmeasured is not null => new MutantVerdict.Unjudged(unmeasured),
            ReferenceVerdict.Unjudged when run.Completion is NativeTestCompletion.TimedOut => new MutantVerdict.TimedOut(),
            ReferenceVerdict.Unjudged when run.Completion is NativeTestCompletion.Cancelled => new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()),
            ReferenceVerdict.Unjudged unknown => Unknown($"{unknown.Reason}: {unknown.Detail}"),
        };
        var report = engine.WriteSwap(Placement(session, batch, mutant.Id.Value.ToString(CultureInfo.InvariantCulture)).Output, mutant, assembly, run, verdict);
        return (judged, report, run.Completion is NativeTestCompletion.Passed or NativeTestCompletion.TestsFailed ? Row(context, run) : null);

        async Task<NativeTestRun> MutatedAsync(double budgetMs)
        {
            try
            {
                File.Copy(assembly.Assembly, deployed, overwrite: true);
                if (assembly.Symbols is { } pdb)
                {
                    File.Copy(pdb, symbols, overwrite: true);
                }
                else
                {
                    File.Delete(symbols);
                }

                return await workerRuns.RunSuiteAsync(launch, context.Ids, budgetMs, session.Cancellation).ConfigureAwait(false);
            }
            finally
            {
                Revert(context, deployed);
                Revert(context, symbols);
            }
        }
    }

    /// <summary>期限切れの後の対照が、今の機での所要時間を与えなかった理由。元の全テストが同じ結末で終わっていれば不在</summary>
    /// <param name="context">差し替えの文脈</param>
    /// <param name="control">元の bytes に戻した同じ lane での全テストの実行</param>
    /// <param name="limitMs">対照が終わるのを待った長さ</param>
    /// <returns>終わらなければ競合、止められたら中断、それ以外で元と違えば runner の失敗</returns>
    private static UnjudgedCause? Unmeasured(SwapContext context, NativeTestRun control, double limitMs) =>
        control.Completion switch
        {
            NativeTestCompletion.TimedOut => new UnjudgedCause.ContendedTimeout(limitMs),
            NativeTestCompletion.Cancelled => new UnjudgedCause.Interrupted(),
            _ => ReferenceJudgement.Judge(context.Original, control, null) switch
            {
                ReferenceVerdict.Survived => null,
                ReferenceVerdict.Unjudged unknown => new UnjudgedCause.RunnerFailure($"the unmutated control run failed: {unknown.Reason}: {unknown.Detail}"),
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
        foreach (var (test, id) in context.Baseline.Tests.Zip(context.Ids))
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

    /// <summary>lane の file を配備済みのテスト出力の bytes に戻す。元に無ければ消す</summary>
    private static void Revert(SwapContext context, string path)
    {
        var source = Path.Combine(context.TestOutput, Path.GetFileName(path));
        if (File.Exists(source))
        {
            File.Copy(source, path, overwrite: true);
        }
        else
        {
            File.Delete(path);
        }
    }

    /// <summary>directory の中身の再帰的な複写</summary>
    private static void CopyDirectory(string source, string destination)
    {
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
        }
    }
}
