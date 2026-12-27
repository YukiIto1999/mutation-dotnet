namespace Mutation.Domain;

/// <summary>増えていく件数や割合を、いつ伝えるかの間引き</summary>
/// <remarks>
/// 前に伝えてから総数の 20 分の 1 進んだときと、1 分経って少しでも進んだときと、総数に達したときに伝える
/// 割合だけで間引くと、数時間の走行では数十分の間何も伝わらず、進んでいる走行と止まった走行を見分けられない
/// 引き継ぎで件数が減っても、前に伝えた値より進むまで伝えない
/// </remarks>
/// <param name="total">総数。割合なら 100</param>
/// <param name="clock">前に伝えてからの時間を測る時計</param>
public sealed class ProgressCadence(int total, TimeProvider clock)
{
    /// <summary>進みがあるのに伝えないでおく時間の上限</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(1);

    /// <summary>記録の更新の排他</summary>
    private readonly Lock gate = new();

    /// <summary>時間によらず伝える進みの幅</summary>
    private readonly int step = Math.Max(1, total / 20);

    /// <summary>最後に伝えた値</summary>
    private int reported;

    /// <summary>最後に伝えた時刻。まだ伝えていなければ数え始めた時刻</summary>
    private long reportedAt = clock.GetTimestamp();

    /// <summary>この値を今伝えるか。真を返した値を、最後に伝えた値として覚える</summary>
    /// <param name="done">今の件数か割合</param>
    /// <returns>伝えるなら真</returns>
    public bool Due(int done)
    {
        lock (gate)
        {
            if (
                done <= reported
                || (
                    done - reported < step
                    && done != total
                    && clock.GetElapsedTime(reportedAt) < Longest
                )
            )
            {
                return false;
            }

            reported = done;
            reportedAt = clock.GetTimestamp();
            return true;
        }
    }
}
