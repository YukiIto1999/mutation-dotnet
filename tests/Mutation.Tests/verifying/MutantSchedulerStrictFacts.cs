using CsCheck;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class MutantSchedulerFacts
{
    /// <summary>strict は被覆にかかわらず全変異について発見した全テストを発見の順に並べた新規 host の計画を立て即時の未被覆を出さないこと</summary>
    [Test]
    public void Strict_plans_every_mutant_in_a_fresh_host_over_the_whole_roster_in_discovery_order()
    {
        var generator = Gen.Select(
            Gen.Int[0, 20].List[0, 20],
            Gen.Int[1, 8],
            Gen.Bool,
            (covered, testCount, inStatic) => (covered, testCount, inStatic)
        );
        generator.Sample(input =>
        {
            var mutants = Enumerable
                .Range(0, 20)
                .Select(id => Mutant(id, input.inStatic && id % 3 == 0))
                .ToArray();
            var tests = Passing(input.testCount)
                .Select(t => t with { BaselineMs = input.testCount - t.Index.Value })
                .ToArray();
            var outcome = Plan(
                mutants,
                Profile(tests, Coverage(Map(input.covered, input.testCount))),
                Strict
            );
            var discovery = Enumerable
                .Range(0, input.testCount)
                .Select(i => new TestIndex(i))
                .ToArray();
            return outcome.NoCoverageMutants.Count == 0
                && outcome
                    .Plans.Select(p => p.MutantId.Value)
                    .SequenceEqual(Enumerable.Range(0, 20))
                && outcome.Plans.All(p =>
                    p.Execution is MutantExecution.Isolated isolated
                    && isolated.TestOrder.SequenceEqual(discovery)
                );
        });
    }

    /// <summary>strict の予算が発見した全テストの所要時間の和から決まること</summary>
    [Test]
    public async Task Strict_budget_covers_the_whole_roster()
    {
        var tests = new[]
        {
            new TestCaseInfo(new TestIndex(0), "a", 30),
            new TestCaseInfo(new TestIndex(1), "b", 10),
        };
        var outcome = Plan(
            [Mutant(0, inStatic: false)],
            Profile(tests, Coverage(new Dictionary<int, IReadOnlyList<int>>())),
            Strict
        );
        await Assert
            .That(outcome.Plans.Single().Execution.IsolatedSlice.BudgetMs)
            .IsEqualTo(((30d + 10d) * 2) + 2000);
    }

    /// <summary>strict が新規 host での到達の観測による未被覆を基準実行のどの観測にも現れなかった変異にだけ許すこと</summary>
    /// <remarks>
    /// 連番 0 は被覆のない変異
    /// 連番 1 はテストが被覆
    /// 連番 2 は境界外で観測
    /// 連番 3 は static 初期化を引き起こしたテストを持つ変異
    /// </remarks>
    [Test]
    public async Task Strict_allows_no_coverage_only_for_mutants_the_baseline_never_observed()
    {
        var mutants = Enumerable.Range(0, 4).Select(id => Mutant(id, inStatic: false)).ToArray();
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>
            {
                [new MutantId(1)] = [new TestIndex(0)],
            },
            new HashSet<MutantId> { new MutantId(2) },
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>
            {
                [new MutantId(3)] = [new TestIndex(0)],
            }
        );
        var outcome = Plan(mutants, Profile(Passing(1), coverage), Strict);
        await Assert
            .That(outcome.Plans.Select(p => p.NoCoverageIfUnreached).ToArray())
            .IsEquivalentTo([true, false, false, false]);
    }

    /// <summary>strict の static 除外が source 上の static 文脈の変異だけを外し境界外で観測された変異は実行すること</summary>
    [Test]
    public async Task Strict_exclusion_follows_the_source_static_context_not_the_coverage()
    {
        var mutants = new[] { Mutant(0, inStatic: true), Mutant(1, inStatic: false) };
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>(),
            new HashSet<MutantId> { new MutantId(1) },
            null
        );
        var outcome = Plan(
            mutants,
            Profile(Passing(1), coverage),
            Strict with
            {
                ExcludeStatic = true,
            }
        );
        await Assert
            .That(outcome.ExcludedStaticMutants.Select(id => id.Value).ToArray())
            .IsEquivalentTo([0]);
        await Assert
            .That(outcome.Plans.Select(p => p.MutantId.Value).ToArray())
            .IsEquivalentTo([1]);
    }

    /// <summary>前回の検出テストを先に回す指定は review でだけ受け付けて strict では構築を拒むこと</summary>
    [Test]
    public async Task Prior_killers_first_is_rejected_outside_review()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Task.FromResult(
                new ExecutionSettings(
                    1,
                    false,
                    false,
                    false,
                    VerificationMode.Strict,
                    PriorKillersFirst: true
                )
            )
        );
        await Assert.That(ReviewWithPriorKillers.PriorKillersFirst).IsTrue();
    }

    /// <summary>既定の方式が strict であり方式とテストの順序の指定が再利用の同一性へ畳む名前を分けること</summary>
    [Test]
    public async Task Strict_is_the_default_and_each_policy_has_its_own_name()
    {
        var policies = new[]
        {
            new ExecutionSettings(1, false, false, false),
            Review,
            ReviewWithPriorKillers,
        }
            .Select(settings => settings.Policy)
            .ToArray();
        await Assert
            .That(new ExecutionSettings(1, false, false, false).Mode)
            .IsEqualTo(VerificationMode.Strict);
        await Assert.That(policies.Distinct().Count()).IsEqualTo(3);
    }

    private static ExecutionSettings Strict { get; } = new(1, false, false, false);
}
