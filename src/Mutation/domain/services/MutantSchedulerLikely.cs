namespace Mutation.Domain;

public static partial class MutantScheduler
{
    /// <summary>全件検査の前に、変異を検出しそうなテストだけを新規 process で試す実行形</summary>
    /// <param name="tests">先に試すテスト</param>
    /// <param name="baselineMs">先に試すテストの、変異のない実行での所要時間</param>
    /// <returns>検出だけを採る実行形</returns>
    public static MutantExecution.Isolated Trial(
        IReadOnlyList<TestIndex> tests,
        double baselineMs
    ) => new(tests, TimeBudget(baselineMs)) { Partial = true };

    /// <summary>新規 process での全件検査の前に試す、変異を検出しそうなテストの選び方</summary>
    /// <remarks>
    /// 全名簿の一回より十分に短い部分だけを、短い単位から選ぶ。検出の多くは部分だけで決まり、外れても余分な費用は一回の半分に収まる
    /// テストが宣言した順や依存を欠かないよう、直列の対照の単位を分けずに選ぶ。分けると、変異がなくても失敗する部分ができ、毎回の対照が無駄になる
    /// </remarks>
    private sealed class LikelyTests
    {
        /// <summary>先に試す意味のある、全テストの所要時間の下限。これより短い名簿では process の起動のほうが高くつく</summary>
        private const double SuiteFloorMs = 5000.0;

        /// <summary>先に試すテストの所要時間の合計の、全テストの所要時間に対する上限の比</summary>
        private const double SuiteShare = 0.5;

        /// <summary>直列の対照の単位と、並列の一括対照でのテストの所要時間の和</summary>
        private readonly (IReadOnlyList<TestIndex> Tests, double Ms)[] units;

        /// <summary>テストの属する単位の位置</summary>
        private readonly Dictionary<TestIndex, int> unitOf;

        /// <summary>直列の対照の被覆</summary>
        private readonly CoverageMap coverage;

        /// <summary>file ごとの、その変異のどれかを直列の対照で通ったテスト。static 初期化で効く変異は、使う側のテストが検出するために引く</summary>
        private readonly Lazy<Dictionary<string, TestIndex[]>> testsByFile;

        /// <summary>選ぶ単位の所要時間の合計の上限</summary>
        private readonly double limitMs;

        /// <summary>選ぶのに要る表の構築</summary>
        /// <param name="candidates">検査する変異</param>
        /// <param name="baseline">並列の一括対照の観測</param>
        /// <param name="walk">直列の対照の観測</param>
        public LikelyTests(
            IReadOnlyList<Mutant> candidates,
            BaselineProfile baseline,
            WalkBasis walk
        )
        {
            coverage = walk.Coverage;
            var durations = baseline.Tests.ToDictionary(
                test => test.Index,
                test => test.BaselineMs
            );
            units = [.. walk.Units.Select(unit => (unit, unit.Sum(test => durations[test])))];
            unitOf = walk
                .Units.SelectMany((unit, position) => unit.Select(test => (test, position)))
                .ToDictionary(pair => pair.test, pair => pair.position);
            limitMs = baseline.SuiteMs < SuiteFloorMs ? 0 : baseline.SuiteMs * SuiteShare;
            testsByFile = new(() =>
                candidates
                    .GroupBy(mutant => mutant.FilePath, StringComparer.Ordinal)
                    .ToDictionary(
                        group => group.Key,
                        group =>
                            group
                                .SelectMany(mutant => coverage.CoveringTests(mutant.Id))
                                .Distinct()
                                .ToArray(),
                        StringComparer.Ordinal
                    )
            );
        }

        /// <summary>一変異を先に試す実行形</summary>
        /// <param name="mutant">変異</param>
        /// <returns>変異を通ったテストの単位を短い順に上限まで並べた実行形。選べなければ不在</returns>
        public MutantExecution.Isolated? For(Mutant mutant)
        {
            if (limitMs <= 0)
            {
                return null;
            }

            IEnumerable<TestIndex> reaching =
            [
                .. coverage.CoveringTests(mutant.Id),
                .. coverage.TriggeringTests(mutant.Id),
            ];
            if (mutant.InStaticContext || coverage.IsAmbient(mutant.Id))
            {
                reaching = reaching.Concat(testsByFile.Value[mutant.FilePath]);
            }

            var chosen = new List<TestIndex>();
            var total = 0.0;
            foreach (
                var (tests, ms) in reaching
                    .Select(test => unitOf[test])
                    .Distinct()
                    .Order()
                    .Select(position => units[position])
                    .OrderBy(unit => unit.Ms)
            )
            {
                if (total + ms > limitMs)
                {
                    break;
                }

                total += ms;
                chosen.AddRange(tests);
            }

            return chosen.Count == 0 || chosen.Count == unitOf.Count ? null : Trial(chosen, total);
        }
    }
}
