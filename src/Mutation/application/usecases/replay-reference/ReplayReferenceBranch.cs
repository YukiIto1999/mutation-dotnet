using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>選べた各変異の、元の build の作業領域での compiler の分岐</summary>
    /// <remarks>
    /// 文書に編集を当てて元の build の csc を起動し、原本から文書を戻す。全ての分岐が元の build と同じ他の入力を読むよう、どの変異の build よりも先に行う。
    /// 戻せなければ以降の変異は分岐せず、通常の SDK の build に任せる
    /// </remarks>
    /// <param name="layout">元の build を済ませた作業領域の配置</param>
    /// <param name="baseline">元の build の成果</param>
    /// <param name="selected">候補群の変異の選択</param>
    /// <param name="timeout">子 process 一つの期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>selected と同じ順の分岐の結果。分岐しなかった変異は不在</returns>
    private async Task<CompilerBranch?[]> BranchAsync(
        ReferenceLayout layout,
        ReferenceBuild baseline,
        Result<ReferenceMutant, ReferenceFailure>[] selected,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        var branches = new CompilerBranch?[selected.Length];
        for (var i = 0; i < selected.Length && !cancellation.IsCancellationRequested; i++)
        {
            if (selected[i].IsFailed(out _, out var mutant) || workspaces.Apply(layout, mutant).IsFailed(out _, out _))
            {
                continue;
            }

            branches[i] = await builds.BranchAsync(baseline, mutant.DocumentPath, timeout, cancellation).ConfigureAwait(false);
            if (workspaces.Restore(layout, mutant.DocumentPath) is not null)
            {
                break;
            }
        }

        return branches;
    }
}
