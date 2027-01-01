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
    /// <param name="execution">検査の方式・static 除外・テストの順序の指定</param>
    /// <param name="priorKillers">
    /// 変異の連番から検出テストの表示名への対応(前回の保存に記載)
    /// review でテストの順序を変える指定のときだけ読む対応
    /// </param>
    /// <returns>実行が要る変異の計画と即時確定した変異の組</returns>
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

        var history = execution.PriorKillersFirst
            ? priorKillers
            : System.Collections.Immutable.ImmutableDictionary<MutantId, string>.Empty;
        return Review(mutants, baseline, execution.ExcludeStatic, history);
    }

    /// <summary>
    /// strict の計画
    /// 直列の対照があれば証明付き共有実行
    /// なければ新規プロセスでの全件検査
    /// </summary>
    /// <remarks>
    /// 実行するテストを選ぶ唯一の根拠は直列の対照で観測した被覆
    /// static 除外は source 上の static 初期化文脈にある変異にだけ効かせて被覆の観測では対象外にしない方式
    /// 理由は利用者が source から範囲を確かめられるようにするため
    /// </remarks>
    private static SchedulingOutcome Strict(
        IReadOnlyList<Mutant> mutants,
        BaselineProfile baseline,
        ExecutionSettings settings
    )
    {
        var excludeStatic = settings.ExcludeStatic;
        var excluded = mutants
            .Where(m => excludeStatic && m.InStaticContext)
            .Select(m => m.Id)
            .ToArray();
        var candidates = mutants.Where(m => !(excludeStatic && m.InStaticContext)).ToArray();
        var isolation = FullSuite(baseline);
        if (baseline.Walk is { } walk && !settings.DetectionMatrix)
        {
            return Walked(candidates, baseline, walk, isolation, excluded);
        }

        return new SchedulingOutcome(
            candidates
                .Select(m => new MutantPlan(m.Id, isolation, Unobserved(baseline.Coverage, m.Id)))
                .ToArray(),
            [],
            excluded
        );
    }

    /// <summary>被覆に依存しない隔離検証のテスト列</summary>
    /// <param name="baseline">元の全テストの観測</param>
    /// <returns>全テストを発見順に実行する計画</returns>
    internal static MutantExecution.Isolated FullSuite(BaselineProfile baseline) =>
        new([.. baseline.Tests.Select(t => t.Index)], TimeBudget(baseline.SuiteMs));

    /// <summary>無変異の所要時間から決める実行時間予算(超えたら無限走行の疑い)</summary>
    /// <param name="baselineMs">無変異での所要時間</param>
    /// <returns>実行時間予算</returns>
    public static double TimeBudget(double baselineMs) => baselineMs * BudgetFactor + BudgetFloorMs;

    /// <summary>基準実行のどの観測もこの変異を通らなかったか</summary>
    private static bool Unobserved(CoverageMap coverage, MutantId id) =>
        coverage.CoveringTests(id).Count == 0
        && coverage.TriggeringTests(id).Count == 0
        && !coverage.IsAmbient(id);

    /// <summary>
    /// review の計画
    /// 基準実行の被覆で実行するテストを選んで常駐 host で行う検査
    /// </summary>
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

                plans.Add(
                    new MutantPlan(
                        mutant.Id,
                        new MutantExecution.Resident(covering, tables.Budget(covering))
                    )
                );
                continue;
            }

            if (excludeStatic)
            {
                excluded.Add(mutant.Id);
                continue;
            }

            plans.Add(new MutantPlan(mutant.Id, tables.StaticExecution(mutant, covering)));
        }

        return new SchedulingOutcome(plans, noCoverage, excluded);
    }
}
