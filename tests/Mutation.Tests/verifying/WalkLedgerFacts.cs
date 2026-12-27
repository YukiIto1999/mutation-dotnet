using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Assertions.Enums;
using TUnit.Core;
using static Mutation.Tests.WalkScript;

namespace Mutation.Tests;

/// <summary>証明付き共有実行の台帳での、扱いの取り下げと新規 process に回す形の検査</summary>
public sealed class WalkLedgerFacts
{
    /// <summary>後の位置の失敗が取り下げるのは、今の worker での成功に基づく扱いだけで、worker を替えればたどり終えたとみなすこと</summary>
    [Test]
    public async Task Successes_of_a_replaced_worker_are_no_longer_withdrawn()
    {
        var plan = Certified(1, 0);
        var ledger = new WalkLedger([plan], Walk(0, 1, 2));
        ledger.Observe(plan, 0, ["W.A"], Stepped(WorkerContract.OutcomeSurvived));
        ledger.Confirm();
        await Assert.That(ledger.Finished).IsFalse();

        ledger.ChangeWorker();

        await Assert.That(ledger.Finished).IsTrue();
        await Assert.That(ledger.RefuteWorker()).IsEmpty();
    }

    /// <summary>位置の対照が失敗して取り下げた扱いを、後から確定として返さないこと</summary>
    [Test]
    public async Task A_refuted_position_leaves_nothing_to_confirm()
    {
        var plan = Certified(1, 0);
        var ledger = new WalkLedger([plan], Walk(0, 1, 2));
        ledger.Observe(plan, 0, ["W.A"], Stepped(WorkerContract.OutcomeKilled, failed: "W.A"));

        await Assert.That(ledger.RefutePosition()).IsEquivalentTo([plan]);

        await Assert.That(ledger.Confirm()).IsEmpty();
        await Assert.That(ledger.Undecided()).IsEmpty();
    }

    /// <summary>前の単位で成功した変異が後の単位で扱いを決めれば、後の位置の失敗でもう一度取り下げないこと</summary>
    /// <param name="outcome">後の単位の結果</param>
    /// <param name="failed">後の単位で失敗したテスト。無ければ不在</param>
    /// <param name="changes">後の単位が変えた状態の根。無ければ不在</param>
    [Test]
    [Arguments(WorkerContract.OutcomeKilled, "W.B", null)]
    [Arguments(WorkerContract.OutcomeSurvived, null, "Target:Registry.Items")]
    public async Task A_mutant_settled_at_a_later_unit_no_longer_rests_on_its_earlier_success(
        string outcome,
        string? failed,
        string? changes
    )
    {
        var plan = Certified(1, 0, 1);
        var ledger = new WalkLedger([plan], Walk(0, 1, 2));
        ledger.Observe(plan, 0, ["W.A"], Stepped(WorkerContract.OutcomeSurvived));
        ledger.Confirm();

        ledger.Observe(plan, 1, ["W.B"], Stepped(outcome, failed: failed, changes: changes));

        await Assert.That(ledger.RefuteWorker()).IsEmpty();
    }

    /// <summary>変異を走らせられる位置が残らなければ、その変異を新規 process に回して未決に残さないこと</summary>
    [Test]
    public async Task Barring_the_last_covering_position_settles_the_mutant()
    {
        var plan = Certified(1, 0);
        var other = Certified(2, 0, 1);
        var ledger = new WalkLedger([plan, other], Walk(0, 1, 2));

        await Assert.That(ledger.Bar([plan, other], 0, "changed")).IsEquivalentTo([plan]);

        await Assert.That(ledger.Undecided()).IsEquivalentTo([other]);
        await Assert.That(ledger.Pending(0)).IsEmpty();
        await Assert.That(ledger.Pending(1)).IsEquivalentTo([other]);
    }

    /// <summary>単位の外のテストの失敗が混じる結果を、単位のテストの失敗があっても検出にしないこと</summary>
    [Test]
    public async Task A_failure_outside_the_unit_is_not_a_detection_even_beside_a_failure_inside()
    {
        var plan = Certified(1, 0);
        var ledger = new WalkLedger([plan], Walk(0, 1, 2));

        var decision = ledger.Observe(
            plan,
            0,
            ["W.A"],
            Stepped(WorkerContract.OutcomeKilled) with
            {
                FailedTestIds = ["W.A", "W.C"],
            }
        );

        await Assert.That(decision).IsTypeOf<WalkDecision.Isolate>();
    }

    /// <summary>新規 process で先に試すテストから、変異を活性化して既に成功したものだけを外すこと</summary>
    [Test]
    public async Task A_fallback_first_tries_only_the_likely_tests_that_have_not_passed()
    {
        var plan = LikelyFirst(1, [0, 1, 2]);
        var ledger = new WalkLedger([plan], Walk(0, 1, 2));
        ledger.Observe(plan, 0, ["W.A"], Stepped(WorkerContract.OutcomeSurvived));
        ledger.Bar([plan], 1, "changed");

        await Assert
            .That(ledger.Fallback(plan).Likely!.TestOrder)
            .IsEquivalentTo([new TestIndex(1), new TestIndex(2)], CollectionOrdering.Matching);
    }

    /// <summary>先に試すテストが全て成功済みなら、空の列を先に試さずに全件を検査すること</summary>
    [Test]
    public async Task A_fallback_whose_likely_tests_all_passed_goes_straight_to_the_whole_roster()
    {
        var plan = LikelyFirst(1, [0]);
        var ledger = new WalkLedger([plan], Walk(0, 1, 2));
        ledger.Observe(plan, 0, ["W.A"], Stepped(WorkerContract.OutcomeSurvived));

        await Assert.That(ledger.Fallback(plan).Likely).IsNull();
    }

    /// <summary>確定できない失敗をした単位を先に試し、その単位が名簿の全てなら同じ列を二度走らせないこと</summary>
    [Test]
    public async Task A_suspected_unit_is_tried_first_unless_it_is_the_whole_roster()
    {
        await Assert
            .That(Suspected(Units([0], [1, 2]), ["W.A"]).Likely!.TestOrder)
            .IsEquivalentTo([new TestIndex(0)]);
        await Assert.That(Suspected(Units([0, 1, 2]), ["W.A", "W.B", "W.C"]).Likely).IsNull();

        static MutantExecution.Isolated Suspected(WalkBasis basis, string[] unit)
        {
            var plan = Certified(1, 0);
            var ledger = new WalkLedger([plan], basis);
            ledger.Doubt([plan], "changed");
            ledger.Observe(plan, 0, unit, Stepped(WorkerContract.OutcomeKilled, failed: "W.A"));
            return ledger.Fallback(plan);
        }
    }

    /// <summary>費やした時間とテストの数に、全ての単位の分を足すこと</summary>
    [Test]
    public async Task Effort_sums_every_unit_the_mutant_ran()
    {
        var plan = Certified(1, 0, 1);
        var ledger = new WalkLedger([plan], Units([0], [1, 2]));
        ledger.Observe(plan, 0, ["W.A"], Stepped(WorkerContract.OutcomeSurvived) with { Ms = 5 });
        ledger.Observe(
            plan,
            1,
            ["W.B", "W.C"],
            Stepped(WorkerContract.OutcomeSurvived, executed: 2) with
            {
                Ms = 7,
            }
        );

        await Assert.That(ledger.Effort(new MutantId(1))).IsEqualTo((12d, 3));
    }

    /// <summary>三件のテスト全てが通り、新規 process では指したテストを先に試す計画</summary>
    private static MutantPlan LikelyFirst(int mutantId, int[] likely)
    {
        var execution = (MutantExecution.Certified)Certified(mutantId, 0, 1, 2).Execution;
        return new MutantPlan(
            new MutantId(mutantId),
            execution with
            {
                Fallback = execution.Fallback with
                {
                    Likely = MutantScheduler.Trial(
                        [.. likely.Select(test => new TestIndex(test))],
                        1
                    ),
                },
            }
        );
    }
}
