using System.Collections.ObjectModel;
using System.Globalization;
using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>検査器の拒否・差し替えの判定・増分 build の判定の合流</summary>
    /// <param name="engine">基準経路(使えなければ不在)</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="state">これまでの判定を持つ対象結果</param>
    /// <param name="candidates">単体の source で判定する候補</param>
    /// <param name="observed">元の名簿(観測が無ければ空)</param>
    /// <param name="probed">検査器の結果</param>
    /// <param name="swapped">差し替えで判定した変異の判定・報告・検出の行</param>
    /// <param name="batch">報告の置き場の中でこの対象の単体検査を指す相対 path</param>
    /// <param name="record">確定した判定の追記先</param>
    /// <returns>単体検査を合流した対象結果</returns>
    private static async Task<TargetResult> JoinAsync(
        ReplayReference? engine,
        PipelineSession session,
        PreparedTarget target,
        TargetResult state,
        Mutant[] candidates,
        IReadOnlyList<TestCaseInfo> observed,
        IReadOnlyDictionary<MutantId, ProbeOutcome> probed,
        IReadOnlyDictionary<
            MutantId,
            (MutantVerdict Verdict, string Report, DetectionRow? Row)
        > swapped,
        string batch,
        Action<MutantId, MutantVerdict> record
    )
    {
        var join = new SourceJoin(session, state, observed.Count);
        var rebuilding = candidates
            .Where(mutant =>
                probed.GetValueOrDefault(mutant.Id) is not ProbeOutcome.Rejected
                && !swapped.ContainsKey(mutant.Id)
            )
            .ToArray();
        var progress = new StageProgress(
            session,
            rebuilding.Length,
            (done, all) => new RunProgress.SourceRebuilt(done, all)
        );
        using var shared = Share(engine, session, target, rebuilding, batch, observed);
        foreach (var mutant in candidates)
        {
            if (swapped.TryGetValue(mutant.Id, out var swap))
            {
                join.Swapped(mutant.Id, swap);
            }
            else if (probed.GetValueOrDefault(mutant.Id) is ProbeOutcome.Rejected rejected)
            {
                var output = Placement(
                    session,
                    batch,
                    mutant.Id.Value.ToString(CultureInfo.InvariantCulture)
                ).Output;
                join.Rejected(mutant.Id, rejected, engine!.WriteProbe(output, mutant, rejected));
            }
            else
            {
                await RebuildAsync(shared, session, join, mutant, observed, record)
                    .ConfigureAwait(false);
                progress.Step();
            }
        }

        return Joined(state, join, probed);
    }

    /// <summary>集めた判定・検出の行・根拠・時間と検査器にかけられなかった理由を足した対象結果</summary>
    /// <param name="state">これまでの判定を持つ対象結果</param>
    /// <param name="join">この回の単体検査の集まり</param>
    /// <param name="probed">検査器の結果</param>
    /// <returns>単体検査を合流した対象結果</returns>
    private static TargetResult Joined(
        TargetResult state,
        SourceJoin join,
        IReadOnlyDictionary<MutantId, ProbeOutcome> probed
    ) =>
        state with
        {
            Verdicts = join.Verdicts,
            Tests = join.Tests,
            Detections = join.Rows,
            MutantTimings = join.Timings,
            ProbeMutantIds = join.ProbeIds,
            ProbeUnavailable = (
                state.ProbeUnavailable ?? ReadOnlyDictionary<MutantId, string>.Empty
            )
                .Concat(
                    probed
                        .Where(pair => pair.Value is ProbeOutcome.Unavailable)
                        .Select(pair =>
                            KeyValuePair.Create(
                                pair.Key,
                                ((ProbeOutcome.Unavailable)pair.Value).Reason
                            )
                        )
                )
                .ToDictionary(),
            SourceEvidence = join.Reports,
        };

    /// <summary>
    /// 対象外でない鍵付きの候補が共有する元の build の遅延の持ち主
    /// 該当する候補が無ければ元の build を開かない仕組み
    /// </summary>
    /// <param name="engine">基準経路(使えなければ不在)</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="candidates">単体の source で判定する候補</param>
    /// <param name="batch">報告の置き場の中でこの対象の単体検査を指す相対 path</param>
    /// <param name="observed">
    /// 元の名簿
    /// worker の観測か配備済みのテストの native 実行
    /// </param>
    /// <returns>候補群(基準経路が無ければ不在)</returns>
    private static SourceCohort? Share(
        ReplayReference? engine,
        PipelineSession session,
        PreparedTarget target,
        IEnumerable<Mutant> candidates,
        string batch,
        IReadOnlyList<TestCaseInfo> observed
    )
    {
        if (engine is null)
        {
            return null;
        }

        var members = new List<CohortMember>();
        var positions = new Dictionary<MutantId, int>();
        foreach (var mutant in candidates)
        {
            if (Excluded(session, mutant) || mutant.ReferenceKey is not { } key)
            {
                continue;
            }
            positions.Add(mutant.Id, members.Count);
            var (report, intermediates) = Placement(
                session,
                batch,
                mutant.Id.Value.ToString(CultureInfo.InvariantCulture)
            );
            members.Add(
                new CohortMember(key, mutant.FilePath, mutant.OperatorName, report, intermediates)
            );
        }

        var (output, diagnostics) = Placement(session, batch, "baseline");
        var request = new ReferenceRequest(
            target.Request,
            [],
            null,
            output,
            null,
            [],
            Timeout(session),
            false
        )
        {
            DiagnosticOutput = diagnostics,
            ObservedTests = observed,
            ReferencedProjects = target.ReferencedProjects,
            OutputRoot = session.Request.OutputDirectory,
            OmittedIgnored = session.Request.Execution.OmittedIgnored,
            RosterSelection = RosterSelection(session, observed),
        };
        return new SourceCohort(engine, request, members, positions);
    }

    /// <summary>
    /// trait で除いたテストがあるときに単体の実行を元の名簿に絞る識別子
    /// 除外が無ければ識別子は不在で全件の走行
    /// </summary>
    private static string[]? RosterSelection(
        PipelineSession session,
        IReadOnlyList<TestCaseInfo> observed
    ) =>
        session.Request.Execution.ExcludedTestTraits.IsEmpty
            ? null
            : [.. observed.Select(test => test.Id).OfType<string>()];

    /// <summary>
    /// 確定した判定の追記
    /// 未判定は次の走行で判定し直すので追記なし
    /// </summary>
    private static void RecordSettled(
        Action<MutantId, MutantVerdict> record,
        MutantId id,
        MutantVerdict verdict
    )
    {
        if (verdict is not MutantVerdict.Unjudged)
        {
            record(id, verdict);
        }
    }
}
