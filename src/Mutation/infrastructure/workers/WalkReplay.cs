using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>作り直した worker で前の位置をたどり直すときに省ける位置の記録</summary>
/// <remarks>
/// 不活性の実行で状態を何も変えないと確かめた位置は走らせても走らせなくても次の位置の事前状態を変えないので省略
/// 位置を省いた worker で不活性のテストが失敗すれば指紋に見えない状態に頼るテストがあるのでそれからは省略なし
/// </remarks>
internal sealed class WalkReplay
{
    /// <summary>不活性の実行で状態を何も変えないと確かめた位置</summary>
    private readonly HashSet<int> steady = [];

    /// <summary>今の worker がたどり直しで位置を省いたかどうかを示す値</summary>
    private bool abridged;

    /// <summary>
    /// 省く位置を探しているかどうかを示す値
    /// 省かないと決めた後は偽でたどり直しでの状態の照合なし
    /// </summary>
    internal bool Abridges { get; private set; } = true;

    /// <summary>作り直した worker でたどり直す位置の列(この位置より前の位置から省く位置を除いたもの)</summary>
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

    /// <summary>照合した不活性の実行に基づく省ける位置かどうかの記録</summary>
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

    /// <summary>位置を省いた worker で不活性のテストが失敗したときの省かないたどり直しへの切り替え</summary>
    /// <returns>今の worker が位置を省いていたかどうかを示す値(偽なら切り替えても同じ失敗)</returns>
    internal bool Distrust()
    {
        if (abridged)
        {
            Abridges = false;
        }

        return abridged;
    }
}
