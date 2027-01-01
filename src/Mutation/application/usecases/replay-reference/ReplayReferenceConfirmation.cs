using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>source の行に帰属できない変異の build の失敗が変異によるかの確かめ</summary>
    /// <remarks>
    /// 変異した analyzer が利用側の csc で例外を出すか csc を落とすと error は source の行を指さず記録だけでは外部の障害と区別不能
    /// 無変異の build を同じ期限で挟んで変異の build を再実行
    /// 無変異が通って変異がまた失敗したときだけ失敗を変異に帰属
    /// やり直しが通れば最初の失敗は変異によらないのでやり直した build で判定を続行
    /// </remarks>
    /// <param name="judgement">一件の変異の判定の文脈</param>
    /// <param name="first">最初の失敗</param>
    /// <param name="incremental">元の build を済ませた作業領域で増分 build するか</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>やり直した build のテストの起動か変異に帰属した失敗か帰属できなかった失敗</returns>
    private async Task<Result<NativeTestLaunch, ReferenceFailure>> ConfirmFailureAsync(
        ReferenceTrial judgement,
        ReferenceFailure first,
        bool incremental,
        CancellationToken cancellation
    )
    {
        if (
            await ControlFailureAsync(judgement, incremental, cancellation).ConfigureAwait(false) is
            { } unusable
        )
        {
            return Result.Failed(
                first with
                {
                    Detail =
                        $"{first.Detail}{Environment.NewLine}続けて行った無変異の build も失敗した ({unusable.Stage}): {unusable.Detail}",
                }
            );
        }

        var again = await BuildMutantAsync(judgement, "mutant-retry", incremental, cancellation)
            .ConfigureAwait(false);
        return again.IsFailed(out var failed, out _) && Unattributed(failed.Failure)
            ? Result.Failed(
                new ReferenceFailure(
                    IReferenceBuilds.ReproducedStage,
                    $"無変異の build は成功し、変異の build は二度とも失敗した。{failed.Failure.Detail}"
                )
            )
            : again;
    }

    /// <summary>変異の build の失敗の対照とする今の機での無変異の build の失敗(成功すれば不在)</summary>
    private async Task<ReferenceFailure?> ControlFailureAsync(
        ReferenceTrial judgement,
        bool incremental,
        CancellationToken cancellation
    )
    {
        var evidence = BuildEvidence(judgement.Request, "control");
        if (incremental)
        {
            return await builds
                .RebuildAsync(
                    judgement.Projects,
                    evidence,
                    judgement.Control,
                    judgement.Request.Timeout,
                    cancellation
                )
                .ConfigureAwait(false);
        }

        var built = await MaterializeAndBuildAsync(
                judgement.Layout,
                null,
                judgement.Projects,
                evidence,
                judgement.Control,
                judgement.Request.Timeout,
                cancellation
            )
            .ConfigureAwait(false);
        return built.IsFailed(out var failed, out _) ? failed.Failure : null;
    }

    /// <summary>build は始まったが失敗を source の行に帰属できなかったかどうかの判定</summary>
    private static bool Unattributed(ReferenceFailure failure) =>
        failure.Stage
            is IReferenceBuilds.InfrastructureStage
                or IReferenceBuilds.InfrastructureTimeoutStage;
}
