

using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>baseline 観測から被覆表と名簿への写像の検査</summary>
public sealed class BaselineMappingFacts
{
    /// <summary>hit がテスト連番へ帰属し、名簿が観測順に並ぶこと</summary>
    [Test]
    public async Task Hits_are_attributed_to_test_indexes()
    {
        var outcome = BaselineMapping.Map(
            [
                new WorkerTestResult("t-a", "A", 10, true, [0, 1], 5, []),
                new WorkerTestResult("t-b", "B", 20, true, [1], 7, []),
            ],
            []
        );
        await Assert.That(outcome.Roster.Ids.SequenceEqual(["t-a", "t-b"])).IsTrue();
        await Assert.That(outcome.Roster.ProbeCounts.SequenceEqual([5L, 7L])).IsTrue();
        await Assert.That(outcome.Coverage.CoveringTests(new MutantId(0)).SequenceEqual([new TestIndex(0)])).IsTrue();
        await Assert.That(outcome.Coverage.CoveringTests(new MutantId(1)).SequenceEqual([new TestIndex(0), new TestIndex(1)])).IsTrue();
    }

    /// <summary>static hit が引き起こしたテストへ帰属し、ambient にも数えられること</summary>
    [Test]
    public async Task Static_hits_become_triggering_and_ambient()
    {
        var outcome = BaselineMapping.Map(
            [new WorkerTestResult("t-a", "A", 10, true, [], 1, [3])],
            [9]
        );
        await Assert.That(outcome.Coverage.TriggeringTests(new MutantId(3)).SequenceEqual([new TestIndex(0)])).IsTrue();
        await Assert.That(outcome.Coverage.IsAmbient(new MutantId(3))).IsTrue();
        await Assert.That(outcome.Coverage.IsAmbient(new MutantId(9))).IsTrue();
        await Assert.That(outcome.Coverage.IsAmbient(new MutantId(0))).IsFalse();
    }

    /// <summary>連番で引く列の件数が食い違う名簿と観測を、両方の件数を示して拒むこと</summary>
    [Test]
    public async Task Rosters_with_disagreeing_lengths_are_rejected_with_both_counts()
    {
        var roster = Assert.Throws<ArgumentException>(() => _ = new TestRoster(["a", "b", "c"], [1, 2, 3, 4, 5]));
        await Assert.That(roster.Message).Contains("3");
        await Assert.That(roster.Message).Contains("5");

        var coverage = new CoverageMap(new Dictionary<MutantId, IReadOnlyList<TestIndex>>(), new HashSet<MutantId>(), null);
        var profile = Assert.Throws<ArgumentException>(
            () => _ = new BaselineProfile([new TestCaseInfo(new TestIndex(0), "A", 1, true)], new TestRoster(["a", "b"], [1, 2]), coverage, 1));
        await Assert.That(profile.Message).Contains("1");
        await Assert.That(profile.Message).Contains("2");
    }

    /// <summary>baseline の不成立の理由に、落ちたテストの名前と worker が伝えた失敗の記述が残ること</summary>
    [Test]
    public async Task Failed_baseline_reason_carries_the_failure_text_of_the_failing_test()
    {
        var outcome = BaselineMapping.Map(
            [
                new WorkerTestResult("t-a", "A", 10, true, [], 0, [], WorkerContract.StatusPassed),
                new WorkerTestResult("t-b", "B", 20, false, [], 0, [], WorkerContract.StatusFailed,
                    "failed: Npgsql.PostgresException: 42703: column \"status\" does not exist\nat B.Run()"),
            ],
            []
        );

        var reason = WorkerRuns.FailedBaseline(outcome, original: false);

        await Assert.That(reason).IsNotNull();
        await Assert.That(reason!).Contains("inactive baseline did not pass 1 of 2 tests: B\n");
        await Assert.That(reason).Contains("t-b (B): failed: Npgsql.PostgresException: 42703: column \"status\" does not exist\nat B.Run()");
        await Assert.That(WorkerRuns.FailedBaseline(outcome, original: true)).StartsWith("original baseline did not pass 1 of 2 tests: B\n");
        var passing = BaselineMapping.Map([new WorkerTestResult("t-a", "A", 10, true, [], 0, [], WorkerContract.StatusPassed)], []);
        await Assert.That(WorkerRuns.FailedBaseline(passing, original: true)).IsNull();
    }

    /// <summary>落ちたテストが多ければ、名前は 50 件までを並べて残りの件数を添え、失敗の記述は先頭の 3 件だけにすること</summary>
    /// <param name="count">落ちたテストの数</param>
    /// <param name="rest">名前の列の後に続く文字列</param>
    [Test]
    [Arguments(50, "T49\n")]
    [Arguments(52, "T49 (and 2 more)\n")]
    public async Task A_long_list_of_failed_tests_is_cut_to_the_first_names(int count, string rest)
    {
        var outcome = BaselineMapping.Map(
            [.. Enumerable.Range(0, count).Select(at => new WorkerTestResult($"t{at}", $"T{at}", 10, false, [], 0, [], WorkerContract.StatusFailed, at == 1 ? null : $"failure {at}"))],
            []
        );

        await Assert.That(WorkerRuns.FailedBaseline(outcome, original: false)).IsEqualTo(
            $"inactive baseline did not pass {count} of {count} tests: {string.Join(", ", Enumerable.Range(0, 49).Select(at => $"T{at}"))}, {rest}"
            + "t0 (T0): failure 0\nt1 (T1): the runner reported no failure text\nt2 (T2): failure 2");
    }
}
