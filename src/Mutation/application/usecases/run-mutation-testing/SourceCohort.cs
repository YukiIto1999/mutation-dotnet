using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>review の単体ソース候補群が共有する元の build を、最初の候補の判定で一度だけ開いて持つ</summary>
/// <remarks>
/// 開けなかった失敗は残りの候補にも同じ失敗として返し、元の build をやり直さず、どの判定も作らない。
/// 破棄で候補群の作業 directory を消す
/// </remarks>
/// <param name="engine">基準経路</param>
/// <param name="request">共有する元の build とテストの入力</param>
/// <param name="members">候補群</param>
/// <param name="positions">各変異の候補群での位置</param>
internal sealed class SourceCohort(
    ReplayReference engine,
    ReferenceRequest request,
    IReadOnlyList<CohortMember> members,
    IReadOnlyDictionary<MutantId, int> positions
) : IDisposable
{
    /// <summary>開いた候補群か開けなかった失敗。まだ開いていなければ不在</summary>
    private Result<ReferenceCohort, ReferenceFailure>? opened;

    /// <summary>変異が候補群にあれば、その位置を返す</summary>
    public bool TryGetPosition(MutantId id, out int index) => positions.TryGetValue(id, out index);

    /// <summary>候補群の一件の変異の判定。最初の呼び出しで元の build と元の全テストの実行を行う</summary>
    /// <param name="index">候補群での位置</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>判定か、元の build を共有できない失敗か、この変異だけの選択の失敗</returns>
    public async Task<Result<ReferenceOutcome.Judged, ReferenceFailure>> JudgeAsync(
        int index,
        CancellationToken cancellation
    )
    {
        opened ??= await engine
            .OpenCohortAsync(request, members, cancellation)
            .ConfigureAwait(false);
        return opened.Value.IsFailed(out var failed, out var cohort)
            ? failed
            : await engine
                .JudgeInCohortAsync(cohort, index, members[index], cancellation)
                .ConfigureAwait(false);
    }

    /// <summary>開いた候補群の作業 directory の除去</summary>
    public void Dispose()
    {
        if (opened.HasValue && !opened.Value.IsFailed(out _, out var cohort))
        {
            cohort.Dispose();
        }
    }
}
