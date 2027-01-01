using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>baseline 観測から被覆表と名簿への写像の検査</summary>
public sealed class BaselineMappingFacts
{
    /// <summary>hit がテスト連番へ帰属し名簿が観測順に並ぶこと</summary>
    [Test]
    public async Task Hits_are_attributed_to_test_indexes()
    {
        var outcome = BaselineMapping.Map(
            [
                new WorkerTestResult("t-a", "A", 10, WorkerContract.StatusPassed, [0, 1], 5, []),
                new WorkerTestResult("t-b", "B", 20, WorkerContract.StatusPassed, [1], 7, []),
            ],
            []
        );
        await Assert.That(outcome.Roster.Ids.SequenceEqual(["t-a", "t-b"])).IsTrue();
        await Assert.That(outcome.Roster.ProbeCounts.SequenceEqual([5L, 7L])).IsTrue();
        await Assert.That(outcome.SuiteMs).IsEqualTo(30);
        await Assert
            .That(outcome.Coverage.CoveringTests(new MutantId(0)).SequenceEqual([new TestIndex(0)]))
            .IsTrue();
        await Assert
            .That(
                outcome
                    .Coverage.CoveringTests(new MutantId(1))
                    .SequenceEqual([new TestIndex(0), new TestIndex(1)])
            )
            .IsTrue();
    }

    /// <summary>一括の対照では通ったテストの分からない変異を区別して名簿の全件の所要時間に一括の実測を使うこと</summary>
    [Test]
    public async Task A_batch_control_keeps_its_own_duration_and_marks_unattributed_mutants()
    {
        var outcome = BaselineMapping.Map(
            [
                new WorkerTestResult("t-a", "A", 10, WorkerContract.StatusPassed, [], 0, []),
                new WorkerTestResult("t-b", "B", 20, WorkerContract.StatusPassed, [], 0, []),
            ],
            [9],
            batchMs: 12
        );
        await Assert.That(outcome.SuiteMs).IsEqualTo(12);
        await Assert.That(outcome.Coverage.UnknownMutants!).IsEquivalentTo([new MutantId(9)]);
    }

    /// <summary>一つの session で採った被覆では全テストの所要時間に session の実測を使い帰属のない変異を不明にはしないこと</summary>
    [Test]
    public async Task An_attributed_session_keeps_its_own_duration_and_its_attribution()
    {
        var outcome = BaselineMapping.Map(
            [
                new WorkerTestResult("t-a", "A", 10, WorkerContract.StatusPassed, [1], 1, []),
                new WorkerTestResult("t-b", "B", 20, WorkerContract.StatusPassed, [], 0, []),
            ],
            [9],
            sessionMs: 12
        );
        await Assert.That(outcome.SuiteMs).IsEqualTo(12);
        await Assert.That(outcome.Coverage.UnknownMutants).IsNull();
        await Assert
            .That(outcome.Coverage.CoveringTests(new MutantId(1)))
            .IsEquivalentTo([new TestIndex(0)]);
    }

    /// <summary>static hit がそれを引き起こしたテストへ帰属して ambient にも数えられること</summary>
    [Test]
    public async Task Static_hits_become_triggering_and_ambient()
    {
        var outcome = BaselineMapping.Map(
            [new WorkerTestResult("t-a", "A", 10, WorkerContract.StatusPassed, [], 1, [3])],
            [9]
        );
        await Assert
            .That(
                outcome.Coverage.TriggeringTests(new MutantId(3)).SequenceEqual([new TestIndex(0)])
            )
            .IsTrue();
        await Assert.That(outcome.Coverage.IsAmbient(new MutantId(3))).IsTrue();
        await Assert.That(outcome.Coverage.IsAmbient(new MutantId(9))).IsTrue();
        await Assert.That(outcome.Coverage.IsAmbient(new MutantId(0))).IsFalse();
    }

    /// <summary>連番で引く列の件数が名簿と観測で食い違えば両方の件数を示して両者を拒むこと</summary>
    [Test]
    public async Task Rosters_with_disagreeing_lengths_are_rejected_with_both_counts()
    {
        var roster = Assert.Throws<ArgumentException>(() =>
            _ = new TestRoster(["a", "b", "c"], [1, 2, 3, 4, 5])
        );
        await Assert.That(roster.Message).Contains("3");
        await Assert.That(roster.Message).Contains("5");

        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>(),
            new HashSet<MutantId>(),
            null
        );
        var profile = Assert.Throws<ArgumentException>(() =>
            _ = new BaselineProfile(
                [new TestCaseInfo(new TestIndex(0), "A", 1)],
                new TestRoster(["a", "b"], [1, 2]),
                coverage,
                1
            )
        );
        await Assert.That(profile.Message).Contains("1");
        await Assert.That(profile.Message).Contains("2");
    }
}
