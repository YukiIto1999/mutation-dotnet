using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>worker が返したテスト結果から被覆表と素性への写像</summary>
public static class BaselineMapping
{
    /// <summary>観測結果への連番の付与と被覆表と static hit の帰属の組み立て</summary>
    /// <param name="observed">全 worker のテスト結果を連ねた列(全件が成功)</param>
    /// <param name="ambient">個々のテストには帰属させない観測で得た変異の連番</param>
    /// <param name="batchMs">一括対照の所要時間(分担観測では不在)</param>
    /// <param name="sessionMs">
    /// 全件で一つの session の所要時間(被覆をテストごとに帰属させた場合)
    /// それ以外の観測では不在
    /// </param>
    /// <returns>被覆とテストの素性</returns>
    public static BaselineProfile Map(
        IReadOnlyList<WorkerTestResult> observed,
        IReadOnlyList<int> ambient,
        double? batchMs = null,
        double? sessionMs = null
    )
    {
        var tests = new List<TestCaseInfo>();
        var testIds = new List<string>();
        var probeCounts = new List<long>();
        var testsByMutant = new Dictionary<MutantId, List<TestIndex>>();
        var staticTestsByMutant = new Dictionary<MutantId, List<TestIndex>>();
        var ambientSet = ambient.Select(id => new MutantId(id)).ToHashSet();
        foreach (var (result, index) in observed.Select((r, i) => (r, new TestIndex(i))))
        {
            tests.Add(new TestCaseInfo(index, result.Name, result.Ms, result.Id));
            testIds.Add(result.Id);
            probeCounts.Add(result.ProbeCount);
            Attribute(testsByMutant, result.Hits, index);
            Attribute(staticTestsByMutant, result.StaticHits, index);
            ambientSet.UnionWith(result.StaticHits.Select(id => new MutantId(id)));
        }

        var coverage = new CoverageMap(
            testsByMutant.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<TestIndex>)pair.Value
            ),
            ambientSet,
            staticTestsByMutant.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<TestIndex>)pair.Value
            )
        )
        {
            UnknownMutants = batchMs.HasValue ? ambientSet : null,
        };
        return new BaselineProfile(
            tests,
            new TestRoster(testIds, probeCounts),
            coverage,
            batchMs ?? sessionMs ?? tests.Sum(test => test.BaselineMs)
        );
    }

    /// <summary>観測された変異をそのテスト連番に帰属させる処理</summary>
    private static void Attribute(
        Dictionary<MutantId, List<TestIndex>> byMutant,
        IReadOnlyList<int> mutantIds,
        TestIndex testIndex
    )
    {
        foreach (var rawId in mutantIds)
        {
            var mutantId = new MutantId(rawId);
            if (!byMutant.TryGetValue(mutantId, out var list))
            {
                list = [];
                byMutant[mutantId] = list;
            }

            list.Add(testIndex);
        }
    }
}
