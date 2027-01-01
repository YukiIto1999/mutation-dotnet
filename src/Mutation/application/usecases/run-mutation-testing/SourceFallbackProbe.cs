using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>対象外でない候補ごとの compile の検査器の結果</summary>
    /// <param name="engine">基準経路(使えなければ不在)</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="candidates">単体の source で判定する候補</param>
    /// <param name="emitDirectory">受け入れた変異で変わる assembly を書く directory</param>
    /// <param name="record">拒否を確定した変異の判定の追記先</param>
    /// <returns>変異の連番から検査器の結果への対応(基準経路が無いか取り消されていれば空)</returns>
    private static async Task<IReadOnlyDictionary<MutantId, ProbeOutcome>> ProbeAsync(
        ReplayReference? engine,
        PipelineSession session,
        PreparedTarget target,
        IReadOnlyList<Mutant> candidates,
        string emitDirectory,
        Action<MutantId, MutantVerdict> record
    )
    {
        var eligible = candidates.Where(mutant => !Excluded(session, mutant)).ToArray();
        if (engine is null || eligible.Length == 0 || session.Cancellation.IsCancellationRequested)
        {
            return new Dictionary<MutantId, ProbeOutcome>();
        }

        var results = new Dictionary<MutantId, ProbeOutcome>();
        var probeable = new List<Mutant>();
        foreach (var mutant in eligible)
        {
            if (Unprobeable(target, mutant) is { } unavailable)
            {
                results[mutant.Id] = unavailable;
            }
            else
            {
                probeable.Add(mutant);
            }
        }

        if (probeable.Count > 0 && target is { SubjectBinlog: { } binlog, Subject: { } sut })
        {
            var outcomes = await engine
                .ProbeAsync(
                    new ProbeSubject(
                        binlog,
                        sut,
                        target.Request.TestProjectPath,
                        target.TestAssemblyPath
                    ),
                    probeable,
                    emitDirectory,
                    Probed(session, probeable.Count, record),
                    Timeout(session),
                    session.Cancellation
                )
                .ConfigureAwait(false);
            foreach (var (mutant, outcome) in probeable.Zip(outcomes))
            {
                results[mutant.Id] = outcome;
            }
        }

        return results;
    }

    /// <summary>検査器が変異一件を調べ終えるたびの進行の通知と拒否を確定した判定の追記</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="count">検査器にかける候補の件数</param>
    /// <param name="record">拒否を確定した変異の判定の追記先</param>
    /// <returns>検査器に渡す通知先</returns>
    private static Action<Mutant, ProbeOutcome> Probed(
        PipelineSession session,
        int count,
        Action<MutantId, MutantVerdict> record
    )
    {
        var progress = new StageProgress(
            session,
            count,
            (done, total) => new RunProgress.SourceProbed(done, total)
        );
        return (mutant, outcome) =>
        {
            progress.Step();
            if (outcome is ProbeOutcome.Rejected rejected)
            {
                record(mutant.Id, new MutantVerdict.CompileError(rejected.Detail));
            }
        };
    }

    /// <summary>候補を compile の検査器にかけられない理由(かけられるなら不在)</summary>
    /// <param name="target">準備済みの対象</param>
    /// <param name="mutant">単体の source で判定する候補</param>
    /// <returns>source の編集として表せないか対象の csc の記録が無ければその理由</returns>
    private static ProbeOutcome.Unavailable? Unprobeable(PreparedTarget target, Mutant mutant)
    {
        if (mutant is not { SourceEdit: not null, SourceDocumentSha256: not null })
        {
            return new ProbeOutcome.Unavailable("source の編集として表せない");
        }

        return target is { SubjectBinlog: not null, Subject: not null }
            ? null
            : new ProbeOutcome.Unavailable("対象を compile した csc の記録が無い");
    }
}
