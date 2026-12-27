using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>作り直した worker での、前の位置のたどり直しで省ける位置の記録</summary>
/// <remarks>
/// 不活性の実行で状態を何も変えないと確かめた位置は、走らせても走らせなくても次の位置の事前状態を変えないので省く
/// 省いた worker で不活性のテストが失敗すれば、指紋に見えない状態に頼るテストがあるので、それからは省かない
/// </remarks>
internal sealed class WalkReplay
{
    /// <summary>不活性の実行で状態を何も変えないと確かめた位置</summary>
    private readonly HashSet<int> steady = [];

    /// <summary>今の worker が、たどり直しで位置を省いたか</summary>
    private bool abridged;

    /// <summary>省く位置を探しているか。省かないと決めた後は偽で、たどり直しで状態を照合しない</summary>
    internal bool Abridges { get; private set; } = true;

    /// <summary>作り直した worker での、この位置より前のたどり直す位置の列。省く位置を含まない</summary>
    /// <param name="position">たどり直した後に続ける位置</param>
    /// <returns>走らせる位置</returns>
    internal IReadOnlyList<int> Before(int position)
    {
        int[] kept =
        [
            .. Enumerable.Range(0, position).Where(i => !Abridges || !steady.Contains(i)),
        ];
        abridged = kept.Length < position;
        return kept;
    }

    /// <summary>照合した不活性の実行からの、省ける位置かの記録</summary>
    /// <param name="position">走らせた位置</param>
    /// <param name="stepped">不活性の実行の一歩</param>
    internal void Learn(int position, WorkerResponse.Stepped stepped)
    {
        if (stepped.Changes.Count == 0 && stepped.LibraryChanges.Count == 0)
        {
            steady.Add(position);
        }
        else
        {
            steady.Remove(position);
        }
    }

    /// <summary>省いた worker で不活性のテストが失敗したときの、省かないたどり直しへの切り替え</summary>
    /// <returns>今の worker が位置を省いていたか。偽なら切り替えても同じ失敗になる</returns>
    internal bool Distrust()
    {
        if (abridged)
        {
            Abridges = false;
        }

        return abridged;
    }
}
