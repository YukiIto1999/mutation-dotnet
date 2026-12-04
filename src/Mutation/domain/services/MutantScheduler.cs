
namespace Mutation.Domain;

/// <summary>基準実行の観測と検査の方式から変異ごとの実行計画を導く純粋な計算</summary>
public static partial class MutantScheduler
{
    /// <summary>baseline の所要時間に掛ける予算の係数</summary>
    private const double BudgetFactor = 2.0;

    /// <summary>短いテストでも保証する予算の下駄</summary>
    private const double BudgetFloorMs = 2000.0;

    /// <summary>全変異の実行計画と即時確定する結果の算出</summary>
    /// <param name="mutants">検査対象の変異の列</param>
    /// <param name="baseline">基準実行で観測したテストの素性と名簿と被覆</param>
    /// <param name="execution">検査の方式、static 除外、テストの順序の指定</param>
    /// <param name="priorKillers">前回の保存が記す、変異の連番から検出テストの表示名への対応。review でテストの順序を変える指定のときだけ読む</param>
    /// <returns>実行が要る変異の計画と、即時確定した変異の組</returns>
    public static SchedulingOutcome Plan(
        IReadOnlyList<Mutant> mutants,
        BaselineProfile baseline,
        ExecutionSettings execution,
        IReadOnlyDictionary<MutantId, string> priorKillers
    )
    {
        if (execution.Mode == VerificationMode.Strict)
        {
            return Strict(mutants, baseline, execution);
        }

        var history = execution.PriorKillersFirst ? priorKillers : System.Collections.Immutable.ImmutableDictionary<MutantId, string>.Empty;
        return Review(mutants, baseline, execution.ExcludeStatic, history);
    }

    /// <summary>独立性を確認できない対象を新規プロセスで全件検査する strict の計画</summary>
    /// <remarks>
    /// 独立性を確認した全件対照だけが被覆による選択の根拠
    /// static 除外は source 上の static 初期化文脈にある変異にだけ効かせ、被覆の観測では対象外にしない。利用者が source から範囲を確かめられるようにするため
    /// 基準実行が発見した全テストに成功していなければ、変異のもとでの失敗を元からの失敗と見分けられないので、実行せず未判定にする
    /// </remarks>
    private static SchedulingOutcome Strict(IReadOnlyList<Mutant> mutants, BaselineProfile baseline, ExecutionSettings settings)
    {
        var excludeStatic = settings.ExcludeStatic;
        var excluded = mutants.Where(m => excludeStatic && m.InStaticContext).Select(m => m.Id).ToArray();
        var candidates = mutants.Where(m => !(excludeStatic && m.InStaticContext)).ToArray();
        if (StrictBlocker(baseline.Tests) is { } blocker)
        {
            return new SchedulingOutcome([], [], excluded, candidates.ToDictionary(m => m.Id, _ => (UnjudgedCause)blocker));
        }

        var isolation = PassingSuite(baseline);
        if (baseline.Walk is { } walk && !settings.DetectionMatrix)
        {
            return Walked(candidates, baseline, walk, isolation, excluded);
        }

        if (baseline.IndependenceFingerprint is not { } fingerprint || settings.DetectionMatrix)
        {
            return new SchedulingOutcome(candidates.Select(m => new MutantPlan(m.Id, isolation, Unobserved(baseline.Coverage, m.Id))).ToArray(),
                [], excluded, new Dictionary<MutantId, UnjudgedCause>());
        }

        var plans = new List<MutantPlan>();
        var noCoverage = new List<MutantId>();
        foreach (var candidate in candidates)
        {
            var tests = baseline.Coverage.CoveringTests(candidate.Id);
            if (candidate.InStaticContext || baseline.Coverage.IsAmbient(candidate.Id))
                plans.Add(new MutantPlan(candidate.Id, isolation, Unobserved(baseline.Coverage, candidate.Id)));
            else if (tests.Count == 0)
                noCoverage.Add(candidate.Id);
            else
                plans.Add(new MutantPlan(candidate.Id, new MutantExecution.Independent(tests, isolation, fingerprint)));
        }
        return new SchedulingOutcome(plans, noCoverage, excluded, new Dictionary<MutantId, UnjudgedCause>());
    }

    /// <summary>被覆に依存しない隔離検証のテスト列</summary>
    /// <param name="baseline">元版でのテストごとの成否</param>
    /// <returns>元版で成功した全テストを発見順に実行する計画</returns>
    internal static MutantExecution.Isolated PassingSuite(BaselineProfile baseline)
    {
        var order = baseline.Tests.Where(t => t.BaselinePassed).Select(t => t.Index).OrderBy(i => i.Value).ToArray();
        var elapsed = order.Length == baseline.Tests.Count && baseline.BatchMs is { } batch
            ? batch
            : baseline.Tests.Sum(t => t.BaselinePassed ? t.BaselineMs : 0);
        return new(order, TimeBudget(elapsed));
    }

    /// <summary>無変異の所要時間からの実行時間予算。これを超えたら無限走行を疑う</summary>
    /// <param name="baselineMs">無変異での所要時間</param>
    /// <returns>実行時間予算</returns>
    public static double TimeBudget(double baselineMs) => baselineMs * BudgetFactor + BudgetFloorMs;

    /// <summary>strict の計画を立てられない基準実行の理由。立てられれば不在</summary>
    private static UnjudgedCause.RunnerFailure? StrictBlocker(IReadOnlyList<TestCaseInfo> tests)
    {
        if (tests.Count == 0)
        {
            return new UnjudgedCause.RunnerFailure("the unmutated baseline discovered no tests");
        }

        return tests.Any(t => !t.BaselinePassed) ? new UnjudgedCause.RunnerFailure("the unmutated baseline did not pass every discovered test") : null;
    }

    /// <summary>基準実行のどの観測もこの変異を通らなかったか</summary>
    private static bool Unobserved(CoverageMap coverage, MutantId id) =>
        coverage.CoveringTests(id).Count == 0 && coverage.TriggeringTests(id).Count == 0 && !coverage.IsAmbient(id);

    /// <summary>review の計画。基準実行の被覆で実行するテストを選び、常駐 host で検査する</summary>
    private static SchedulingOutcome Review(
        IReadOnlyList<Mutant> mutants,
        BaselineProfile baseline,
        bool excludeStatic,
        IReadOnlyDictionary<MutantId, string> priorKillers
    )
    {
        var coverage = baseline.Coverage;
        var tables = new SchedulingTables(mutants, baseline, priorKillers);
        var plans = new List<MutantPlan>();
        var noCoverage = new List<MutantId>();
        var excluded = new List<MutantId>();
        foreach (var mutant in mutants)
        {
            var covering = tables.Covering(mutant);
            if (!mutant.InStaticContext && !coverage.IsAmbient(mutant.Id))
            {
                if (covering.Length == 0)
                {
                    noCoverage.Add(mutant.Id);
                    continue;
                }

                plans.Add(new MutantPlan(mutant.Id, new MutantExecution.Resident(covering, tables.Budget(covering))));
                continue;
            }

            if (excludeStatic)
            {
                excluded.Add(mutant.Id);
                continue;
            }

            if (tables.StaticExecution(mutant, covering) is not { } execution)
            {
                noCoverage.Add(mutant.Id);
                continue;
            }

            plans.Add(new MutantPlan(mutant.Id, execution));
        }

        return new SchedulingOutcome(plans, noCoverage, excluded, new Dictionary<MutantId, UnjudgedCause>());
    }
}
