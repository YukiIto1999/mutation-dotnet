using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public sealed partial class WalkLedger
{
    /// <summary>
    /// 被覆する一つの単位を変異を活性化して走らせた一歩からの扱い
    /// 証明できない扱いだけを直ちに決めて残りは位置の対照まで保留
    /// </summary>
    /// <param name="plan">変異の計画</param>
    /// <param name="position">走らせた単位のたどる順の位置</param>
    /// <param name="testIds">走らせた単位のテストの一意識別子</param>
    /// <param name="step">worker が返した一歩の結果</param>
    /// <returns>得た扱い(残りの被覆する単位を待つなら途中)</returns>
    public WalkDecision Observe(
        MutantPlan plan,
        int position,
        IReadOnlyList<string> testIds,
        WorkerResponse.Stepped step
    )
    {
        var mutant = plan.MutantId;
        var (elapsed, executed) = effort[mutant];
        effort[mutant] = (elapsed + step.Ms, executed + (step.ExecutedTests ?? testIds.Count));
        if (step.Outcome == WorkerContract.OutcomeSurvived)
        {
            remaining[mutant].Remove(position);
            if (step.LibraryChanges.Count > 0)
            {
                Doubt(
                    [plan],
                    $"the mutant changed the state of a third-party library reached from {string.Join(", ", step.LibraryChanges.Take(3))}"
                );
            }
        }

        var decision = Judge(mutant, testIds, step);
        if (decision is WalkDecision.Killed && doubts.TryGetValue(mutant, out var doubt))
        {
            suspects[mutant] = position;
            decision = new WalkDecision.Isolate(doubt);
        }

        if (decision is WalkDecision.Isolate)
        {
            Isolate(mutant);
            return decision;
        }

        held.Add((plan, decision));
        if (decision is WalkDecision.Killed)
        {
            resting.Remove(mutant);
        }
        else
        {
            resting[mutant] = plan;
        }

        if (decision is not WalkDecision.Pending)
        {
            decided.Add(mutant);
        }

        return decision;
    }

    /// <summary>
    /// 一歩の結果と残りの被覆する単位と結果を確定できない理由から決まる扱い
    /// 失敗を確定できるかは呼び出し側の判断
    /// </summary>
    private WalkDecision Judge(
        MutantId mutant,
        IReadOnlyList<string> testIds,
        WorkerResponse.Stepped step
    ) =>
        step.Outcome switch
        {
            WorkerContract.OutcomeKilled
                when step.FailedTestIds.Count > 0
                    && step.FailedTestIds.All(id => testIds.Contains(id, StringComparer.Ordinal)) =>
                new WalkDecision.Killed(step.FailedTestIds[0]),
            WorkerContract.OutcomeKilled => new WalkDecision.Isolate(
                "the failed test lies outside the step's unit"
            ),
            WorkerContract.OutcomeHitLimit => new WalkDecision.Isolate(
                "the probe budget was exhausted"
            ),
            WorkerContract.OutcomeSurvived when step.Reached != true => new WalkDecision.Isolate(
                "the covering unit did not reach the mutant"
            ),
            WorkerContract.OutcomeSurvived when step.Changes.Count > 0 => new WalkDecision.Isolate(
                "the mutant left the process state changed"
            ),
            WorkerContract.OutcomeSurvived when remaining[mutant].Count > 0 =>
                new WalkDecision.Pending(),
            WorkerContract.OutcomeSurvived => doubts.TryGetValue(mutant, out var doubt)
                ? new WalkDecision.Isolate(doubt)
                : new WalkDecision.Survived(),
            _ => new WalkDecision.Isolate(
                $"the worker reported an unknown outcome '{step.Outcome}'"
            ),
        };
}
