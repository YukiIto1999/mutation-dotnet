using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class MutantSchedulerFacts
{
    /// <summary>前回の検出テストを先に回す指定が、その識別子のテストを被覆の先頭に移し、被覆の集合は変えないこと</summary>
    [Test]
    public async Task Prior_killer_moves_to_the_front_without_changing_the_covering_set()
    {
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "fast", 10),
            new TestCaseInfo(new TestIndex(1), "slow", 300),
            new TestCaseInfo(new TestIndex(2), "outside", 1),
        };
        var coverage = Coverage(
            new Dictionary<int, IReadOnlyList<int>> { [0] = [0, 1], [1] = [0, 1] }
        );
        var killers = new Dictionary<MutantId, string>
        {
            [new MutantId(0)] = "id-1",
            [new MutantId(1)] = "id-2",
        };
        var outcome = MutantScheduler.Plan(
            [Mutant(0, inStatic: false), Mutant(1, inStatic: false)],
            Profile(tests, coverage),
            ReviewWithPriorKillers,
            killers
        );
        await Assert
            .That(outcome.Plans[0].Execution.ResidentSlice.TestOrder.SequenceEqual(Order(1, 0)))
            .IsTrue();
        await Assert
            .That(outcome.Plans[1].Execution.ResidentSlice.TestOrder.SequenceEqual(Order(0, 1)))
            .IsTrue();
    }

    /// <summary>前回の検出テストを先に回す指定が無ければ、記録があっても順序を変えないこと</summary>
    [Test]
    public async Task Prior_killers_are_ignored_without_the_opt_in()
    {
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "fast", 10),
            new TestCaseInfo(new TestIndex(1), "slow", 300),
        };
        var coverage = Coverage(new Dictionary<int, IReadOnlyList<int>> { [0] = [0, 1] });
        var outcome = MutantScheduler.Plan(
            [Mutant(0, inStatic: false)],
            Profile(tests, coverage),
            Review,
            new Dictionary<MutantId, string> { [new MutantId(0)] = "id-1" }
        );
        await Assert
            .That(outcome.Plans[0].Execution.ResidentSlice.TestOrder.SequenceEqual(Order(0, 1)))
            .IsTrue();
    }

    /// <summary>前回の検出テストを先に回す指定を加えた review の制御</summary>
    private static ExecutionSettings ReviewWithPriorKillers { get; } =
        new(1, false, false, false, VerificationMode.Review, PriorKillersFirst: true);
}
