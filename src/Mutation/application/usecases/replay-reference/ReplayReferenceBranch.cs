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

    /// <summary>対象を compile した build の csc と同じ compiler の検査器での、変異の編集の compile の失敗の確認</summary>
    /// <param name="binlogPath">対象を compile した build の binlog</param>
    /// <param name="sut">対象の csc の呼出し</param>
    /// <param name="mutants">source の編集で表せる変異</param>
    /// <param name="emitDirectory">受け入れた変異の assembly を書く directory。書かせなければ不在</param>
    /// <param name="timeout">検査器の応答一つを待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>mutants と同じ順の、拒否、受け入れ、確定できない理由のいずれか</returns>
    internal Task<IReadOnlyList<CompilerBranch>> ProbeAsync(
        string binlogPath, CscInvocation sut, IReadOnlyList<Mutant> mutants, string? emitDirectory, TimeSpan timeout, CancellationToken cancellation) =>
        builds.ProbeAsync(binlogPath, sut, mutants, emitDirectory, timeout, cancellation);

    /// <summary>compile の検査器が拒否を確定した変異の記録の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="mutant">変異</param>
    /// <param name="rejected">検査器の拒否</param>
    /// <returns>書き出した file の path</returns>
    internal string WriteProbe(string outputDirectory, Mutant mutant, CompilerBranch.Rejected rejected) =>
        reports.WriteProbe(outputDirectory, mutant, rejected.Detail);
}
