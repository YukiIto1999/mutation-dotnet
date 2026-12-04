using Mutation.Domain;

namespace Mutation.Application;

public sealed partial class VerifyMutants
{
    /// <summary>strict で継承した判定のうち実行し直して照合する割合</summary>
    private const double AuditFraction = 0.1;

    /// <summary>strict で継承した、実行で得た判定から、照合のために実行し直す変異の無作為な標本</summary>
    /// <remarks>review と、継承した判定が無い走行では空。標本は一件以上で、走行ごとに選び直す</remarks>
    /// <param name="request">判定確定に要る入力一式</param>
    /// <param name="inherited">継承できた判定</param>
    /// <returns>実行し直す変異の連番</returns>
    private static HashSet<MutantId> AuditSample(VerificationRequest request, IReadOnlyDictionary<MutantId, MutantVerdict> inherited)
    {
        if (request.Execution.Mode != VerificationMode.Strict)
        {
            return [];
        }

        var executed = inherited
            .Where(pair => pair.Value is MutantVerdict.Killed or MutantVerdict.Survived or MutantVerdict.TimedOut)
            .Select(pair => pair.Key)
            .ToArray();
        if (executed.Length == 0)
        {
            return [];
        }

        Random.Shared.Shuffle(executed);
        return [.. executed.Take(Math.Max(1, (int)Math.Ceiling(executed.Length * AuditFraction)))];
    }

    /// <summary>実行し直した標本と継承した判定の照合。一件でも種類が食い違えば、継承をやめて残りも実行する</summary>
    /// <param name="request">判定確定に要る入力一式</param>
    /// <param name="schedule">全変異の計画</param>
    /// <param name="inherited">継承できた判定</param>
    /// <param name="audit">実行し直した標本</param>
    /// <param name="executed">標本を含む実行の判定</param>
    /// <param name="journal">確定ごとの追記先</param>
    /// <returns>食い違えば残りも実行した判定、一致すれば不在</returns>
    private async Task<OrchestrationResult?> AuditAsync(
        VerificationRequest request,
        SchedulingOutcome schedule,
        IReadOnlyDictionary<MutantId, MutantVerdict> inherited,
        HashSet<MutantId> audit,
        OrchestrationResult executed,
        IVerdictJournal journal
    )
    {
        var mismatched = audit.Count(id => executed.Verdicts.GetValueOrDefault(id)?.GetType() != inherited[id].GetType());
        request.Progress(new RunProgress.InheritanceAudited(audit.Count, mismatched));
        if (mismatched == 0)
        {
            return null;
        }

        var rest = schedule.Plans.Where(plan => inherited.ContainsKey(plan.MutantId) && !audit.Contains(plan.MutantId)).ToArray();
        return executed.Overlaid(await RunAsync(request, rest, journal).ConfigureAwait(false));
    }
}
