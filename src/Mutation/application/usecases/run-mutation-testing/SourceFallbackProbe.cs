using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>compile の検査器の、対象外でない候補ごとの結果</summary>
    /// <param name="engine">基準経路。使えなければ不在</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="candidates">単体の source で判定する候補</param>
    /// <param name="emitDirectory">受け入れた変異で変わる assembly を書く directory</param>
    /// <param name="record">拒否を確定した変異の判定の追記先</param>
    /// <returns>変異の連番から検査器の結果への対応。基準経路が無いか取り消されていれば空</returns>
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
            if (mutant is not { SourceEdit: not null, SourceDocumentSha256: not null })
            {
                results[mutant.Id] = new ProbeOutcome.Unavailable("source の編集として表せない");
            }
            else if (target is not { SubjectBinlog: not null, Subject: not null })
            {
                results[mutant.Id] = new ProbeOutcome.Unavailable(
                    "対象を compile した csc の記録が無い"
                );
            }
            else
            {
                probeable.Add(mutant);
            }
        }

        if (probeable.Count > 0 && target is { SubjectBinlog: { } binlog, Subject: { } sut })
        {
            var progress = new StageProgress(
                session,
                probeable.Count,
                (done, total) => new RunProgress.SourceProbed(done, total)
            );
            void Probed(Mutant mutant, ProbeOutcome outcome)
            {
                progress.Step();
                if (outcome is ProbeOutcome.Rejected rejected)
                {
                    record(mutant.Id, new MutantVerdict.CompileError(rejected.Detail));
                }
            }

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
                    Probed,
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
}
