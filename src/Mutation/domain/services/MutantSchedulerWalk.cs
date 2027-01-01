namespace Mutation.Domain;

public static partial class MutantScheduler
{
    /// <summary>直列の対照の順をたどる証明付き共有実行の計画</summary>
    /// <remarks>
    /// 並列の一括対照と直列の対照のどちらでも通らなかった変異は活性化しても実行が変わらないので検査せず被覆なし
    /// static 初期化中かテストの外で通った変異・二つの対照で到達が食い違う変異・fixture を共有するテストが通る変異は新規 process での全件検査の対象
    /// 新規 process での検査では検出しそうなテストを先に別の process で試す手順
    /// 証明付き共有実行から回ってきた変異も同じ手順
    /// </remarks>
    /// <param name="candidates">static 除外の後の変異</param>
    /// <param name="baseline">並列の一括対照の観測</param>
    /// <param name="walk">直列の対照の観測</param>
    /// <param name="isolation">新規 process での全件検査</param>
    /// <param name="excluded">static 除外で外した変異</param>
    /// <returns>証明付き共有実行か新規 process での全件検査の計画と被覆なしの変異</returns>
    private static SchedulingOutcome Walked(
        IReadOnlyList<Mutant> candidates,
        BaselineProfile baseline,
        WalkBasis walk,
        MutantExecution.Isolated isolation,
        IReadOnlyList<MutantId> excluded
    )
    {
        var position = walk
            .Units.SelectMany((unit, index) => unit.Select(test => (test, index)))
            .ToDictionary(pair => pair.test, pair => pair.index);
        var likely = new LikelyTests(candidates, baseline, walk);
        var plans = new List<MutantPlan>();
        var noCoverage = new List<MutantId>();
        foreach (var candidate in candidates)
        {
            var batch = !Unobserved(baseline.Coverage, candidate.Id);
            var serial = !Unobserved(walk.Coverage, candidate.Id);
            if (!batch && !serial)
            {
                noCoverage.Add(candidate.Id);
                continue;
            }

            var observers = walk.Coverage.CoveringTests(candidate.Id);
            var fallback = isolation with { Likely = likely.For(candidate) };
            plans.Add(
                new MutantPlan(
                    candidate.Id,
                    batch != serial || !Certifiable(candidate, walk, observers)
                        ? fallback
                        : new MutantExecution.Certified(
                            [
                                .. observers
                                    .OrderBy(test => position[test])
                                    .ThenBy(test => test.Value),
                            ],
                            fallback
                        )
                )
            );
        }

        return new SchedulingOutcome(plans, noCoverage, excluded);
    }

    /// <summary>被覆テストを事前状態から走らせれば元の実行と同じ結果になると言える変異か</summary>
    private static bool Certifiable(
        Mutant candidate,
        WalkBasis walk,
        IReadOnlyList<TestIndex> observers
    ) =>
        !candidate.InStaticContext
        && observers.Count > 0
        && !walk.Coverage.IsAmbient(candidate.Id)
        && walk.Coverage.TriggeringTests(candidate.Id).Count == 0
        && !observers.Any(walk.SharedFixture.Contains);
}
