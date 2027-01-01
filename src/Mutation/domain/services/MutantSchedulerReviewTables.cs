namespace Mutation.Domain;

public static partial class MutantScheduler
{
    /// <summary>一回の review の計画で使う表引きの束</summary>
    private sealed class SchedulingTables
    {
        /// <summary>変異と被覆テストの対応表</summary>
        private readonly CoverageMap coverage;

        /// <summary>テストの連番から所要時間への対応</summary>
        private readonly Dictionary<TestIndex, double> durationByIndex;

        /// <summary>全テストの所要時間の実測</summary>
        private readonly double suiteMs;

        /// <summary>全テストの所要時間昇順の連番</summary>
        private readonly TestIndex[] allOrdered;

        /// <summary>ファイルごとにその変異群を被覆する全テストの連番</summary>
        private readonly Dictionary<string, TestIndex[]> testsByFile;

        /// <summary>変異の連番から前回それを検出したテストの連番への対応(記録が名簿の一件だけに当たる場合限定)</summary>
        private readonly Dictionary<MutantId, TestIndex> priorKillerByMutant;

        /// <summary>一回の計画に要る表引きの構築</summary>
        public SchedulingTables(
            IReadOnlyList<Mutant> mutants,
            BaselineProfile baseline,
            IReadOnlyDictionary<MutantId, string> priorKillers
        )
        {
            coverage = baseline.Coverage;
            suiteMs = baseline.SuiteMs;
            var tests = baseline.Tests;
            durationByIndex = tests.ToDictionary(t => t.Index, t => t.BaselineMs);
            allOrdered = durationByIndex.OrderBy(p => p.Value).Select(p => p.Key).ToArray();
            testsByFile = mutants
                .GroupBy(m => m.FilePath, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => Ordered(group.SelectMany(m => coverage.CoveringTests(m.Id))),
                    StringComparer.Ordinal
                );
            var byId = Unique(tests.Select(t => (Key: baseline.Roster.Id(t.Index), t.Index)));
            var byName = Unique(tests.Select(t => (Key: t.DisplayName, t.Index)));
            priorKillerByMutant = [];
            foreach (var (mutant, killer) in priorKillers)
            {
                if (
                    byId.TryGetValue(killer, out var index) || byName.TryGetValue(killer, out index)
                )
                {
                    priorKillerByMutant[mutant] = index;
                }
            }
        }

        /// <summary>
        /// 名簿の一件だけに当たる鍵からそのテストの連番への対応
        /// 前回の検出テストはまず識別子で引いて当たらなければ表示名で引く方式
        /// </summary>
        private static Dictionary<string, TestIndex> Unique(
            IEnumerable<(string Key, TestIndex Index)> entries
        ) =>
            entries
                .GroupBy(entry => entry.Key, StringComparer.Ordinal)
                .Where(group => group.Count() == 1)
                .ToDictionary(
                    group => group.Key,
                    group => group.Single().Index,
                    StringComparer.Ordinal
                );

        /// <summary>
        /// 変異を被覆するテスト連番の列
        /// 前回の検出テストが被覆に含まれれば先頭はそのテストで残りは所要時間昇順
        /// </summary>
        /// <remarks>前回の検出テストによる変更は順序だけ(被覆しないテストの追加も被覆するテストの省略もなし)</remarks>
        public TestIndex[] Covering(Mutant mutant)
        {
            var covering = Ordered(coverage.CoveringTests(mutant.Id));
            return
                priorKillerByMutant.TryGetValue(mutant.Id, out var killer)
                && covering.Contains(killer)
                ? [killer, .. covering.Where(index => index != killer)]
                : covering;
        }

        /// <summary>テスト列に応じた実行時間予算</summary>
        /// <remarks>
        /// テストは並列に走るので一件ずつの所要時間の合計はその全件を含む全テストの実測を超える可能性
        /// 長い方を使うと終わらない変異を待つ時間は並列の度合いだけ延長
        /// </remarks>
        public double Budget(IReadOnlyList<TestIndex> order) =>
            TimeBudget(Math.Min(order.Sum(i => durationByIndex[i]), suiteMs));

        /// <summary>
        /// static 文脈の変異に対して全テストを走らせる実行形
        /// 先に走らせるのは static 初期化を引き起こしたテスト・被覆するテスト・同じファイルの変異を被覆するテスト
        /// </summary>
        public MutantExecution.Isolated StaticExecution(Mutant mutant, TestIndex[] covering)
        {
            var isolationOrder = Ordered(coverage.TriggeringTests(mutant.Id))
                .Concat(covering)
                .Concat(testsByFile[mutant.FilePath])
                .Concat(allOrdered)
                .Distinct()
                .ToArray();
            return new MutantExecution.Isolated(isolationOrder, Budget(isolationOrder));
        }

        /// <summary>重複を除いて所要時間昇順に並べた列</summary>
        private TestIndex[] Ordered(IEnumerable<TestIndex> testIndexes) =>
            testIndexes.Distinct().OrderBy(i => durationByIndex[i]).ToArray();
    }
}
