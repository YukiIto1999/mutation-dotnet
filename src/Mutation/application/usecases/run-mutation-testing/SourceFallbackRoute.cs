using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>単体の source の候補の、検査器の拒否、差し替え、増分 build への振り分けの内訳</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="candidates">単体の source で判定する候補</param>
    /// <param name="probed">検査器の結果</param>
    /// <param name="swapped">差し替えで判定した変異</param>
    /// <param name="absence">対象を差し替えで判定できない理由。判定できるか、差し替えを試みていなければ不在</param>
    /// <returns>振り分けの出来事。増分 build へ回した候補は理由ごとに数える</returns>
    private static RunProgress.SourceRouted Routed(
        PipelineSession session, Mutant[] candidates, IReadOnlyDictionary<MutantId, CompilerBranch> probed,
        IReadOnlyDictionary<MutantId, (MutantVerdict Verdict, string Report, DetectionRow? Row)> swapped, string? absence)
    {
        var rejected = 0;
        var reasons = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var mutant in candidates)
        {
            var branch = probed.GetValueOrDefault(mutant.Id);
            if (branch is CompilerBranch.Rejected)
            {
                rejected++;
            }
            else if (!swapped.ContainsKey(mutant.Id) && !Excluded(session, mutant))
            {
                var reason = branch switch
                {
                    CompilerBranch.Unavailable unavailable => unavailable.Reason,
                    CompilerBranch.Compiled { Output: null } compiled => compiled.Unemitted ?? "検査器が変異の assembly を書いていない",
                    CompilerBranch.Compiled { Output.ReferenceUnchanged: false } => "参照 assembly が元と変わる",
                    CompilerBranch.Compiled => absence ?? "差し替えの判定が取り消された",
                    _ => "compiler の検査器にかけていない",
                };
                reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
            }
        }

        return new RunProgress.SourceRouted(candidates.Length, rejected, swapped.Count, [.. reasons.Select(pair => (pair.Key, pair.Value))]);
    }
}
