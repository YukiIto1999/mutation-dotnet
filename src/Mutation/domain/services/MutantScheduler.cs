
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
            return Strict(mutants, baseline, execution.ExcludeStatic);
        }

        var history = execution.PriorKillersFirst ? priorKillers : System.Collections.Immutable.ImmutableDictionary<MutantId, string>.Empty;
        return Review(mutants, baseline, execution.ExcludeStatic, history);
    }

    /// <summary>strict の計画。変異ごとに、事前活性化した新規 host で、発見した全テストを発見の順に実行する</summary>
    /// <remarks>
    /// 基準実行の被覆で実行を省かず、未被覆も即時には確定しない。被覆の観測は、取りこぼしても到達しなかった証拠にならないからである
    /// 基準実行でどの観測もこの変異を通らなかったときだけ、新規 host でも到達しなかったことを確かめた上での未被覆を許す
    /// static 除外は source 上の static 初期化文脈にある変異にだけ効かせ、被覆の観測では対象外にしない。利用者が source から範囲を確かめられるようにするため
    /// 基準実行が発見した全テストに成功していなければ、変異のもとでの失敗を元からの失敗と見分けられないので、実行せず未判定にする
    /// </remarks>
    private static SchedulingOutcome Strict(IReadOnlyList<Mutant> mutants, BaselineProfile baseline, bool excludeStatic)
    {
        var excluded = mutants.Where(m => excludeStatic && m.InStaticContext).Select(m => m.Id).ToArray();
        var candidates = mutants.Where(m => !(excludeStatic && m.InStaticContext)).ToArray();
        if (StrictBlocker(baseline.Tests) is { } blocker)
        {
            return new SchedulingOutcome([], [], excluded, candidates.ToDictionary(m => m.Id, _ => (UnjudgedCause)blocker));
        }

        var roster = baseline.Tests.Select(t => t.Index).OrderBy(i => i.Value).ToArray();
        var budget = ((baseline.BatchMs ?? baseline.Tests.Sum(t => t.BaselineMs)) * BudgetFactor) + BudgetFloorMs;
        var isolation = new MutantExecution.Isolated(roster, budget);
        var plans = candidates
            .Select(m => new MutantPlan(m.Id, isolation, Unobserved(baseline.Coverage, m.Id)))
            .ToArray();
        return new SchedulingOutcome(plans, [], excluded, new Dictionary<MutantId, UnjudgedCause>());
    }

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
