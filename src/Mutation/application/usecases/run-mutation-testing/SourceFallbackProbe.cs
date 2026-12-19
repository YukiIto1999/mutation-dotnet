using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>compile の検査器が拒否を確定した変異。検査器を使えなければ空</summary>
    /// <param name="engine">基準経路。使えなければ不在</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="candidates">単体の source で判定する候補</param>
    /// <returns>変異の連番から検査器の拒否への対応</returns>
    private static async Task<IReadOnlyDictionary<MutantId, CompilerBranch.Rejected>> ProbeAsync(
        ReplayReference? engine, PipelineSession session, PreparedTarget target, IReadOnlyList<Mutant> candidates)
    {
        var probeable = candidates.Where(mutant => !Excluded(session, mutant) && mutant is { SourceEdit: not null, SourceDocumentSha256: not null }).ToArray();
        if (engine is null || target is not { SubjectBinlog: { } binlog, Subject: { } sut } || probeable.Length == 0 || session.Cancellation.IsCancellationRequested)
        {
            return new Dictionary<MutantId, CompilerBranch.Rejected>();
        }

        var branches = await engine.ProbeAsync(binlog, sut, probeable, null, Timeout(session), session.Cancellation).ConfigureAwait(false);
        return probeable.Zip(branches)
            .Where(pair => pair.Second is CompilerBranch.Rejected)
            .ToDictionary(pair => pair.First.Id, pair => (CompilerBranch.Rejected)pair.Second);
    }
}
