using System.Collections.Concurrent;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>判定の一つの段の間に行う入力の見張りと入力が置き換わってから確定した判定の差し止め</summary>
/// <remarks>
/// 判定が確定するたびに行う入力の照合
/// 照合より前に確定した判定は捕捉したときの内容だけから得たので残す方針
/// 置き換わりを見つけたら段を止めてそれより後の判定はどの内容に対する結果か決められないので採らず記録もしない方針
/// </remarks>
internal sealed class InputGate : IAsyncDisposable
{
    /// <summary>入力の見張り</summary>
    private readonly IInputWatch inputs;

    /// <summary>この段の判定が前提にする入力の範囲</summary>
    private readonly InputScope scope;

    /// <summary>利用者の取り消しの要求</summary>
    private readonly CancellationToken requested;

    /// <summary>確定した判定の追記先</summary>
    private readonly Action<MutantId, MutantVerdict> record;

    /// <summary>利用者の取り消しか入力の置き換わりで段を止める要求</summary>
    private readonly CancellationTokenSource stop;

    /// <summary>入力が置き換わる前に確定した判定</summary>
    private readonly ConcurrentDictionary<MutantId, MutantVerdict> admitted = new();

    /// <summary>複数の lane が同時に見つけた置き換わりを一度だけ段の停止に移す排他</summary>
    private readonly object gate = new();

    /// <summary>置き換わった入力(見つけていなければ空)</summary>
    private volatile IReadOnlyList<string> replaced = [];

    /// <summary>段を止める要求を受け手に伝える通知</summary>
    private Task stopping = Task.CompletedTask;

    /// <summary>
    /// 段の開始
    /// 入力が既に置き換わっていれば始めから停止状態
    /// </summary>
    /// <param name="inputs">入力の見張り</param>
    /// <param name="scope">この段の判定が前提にする入力の範囲</param>
    /// <param name="record">複数の lane から呼ぶ確定した判定の追記先</param>
    /// <param name="requested">利用者の取り消しの要求</param>
    public InputGate(
        IInputWatch inputs,
        InputScope scope,
        Action<MutantId, MutantVerdict> record,
        CancellationToken requested
    )
    {
        this.inputs = inputs;
        this.scope = scope;
        this.record = record;
        this.requested = requested;
        stop = CancellationTokenSource.CreateLinkedTokenSource(requested);
        IsReplaced();
    }

    /// <summary>段を止める要求</summary>
    public CancellationToken Cancellation => stop.Token;

    /// <summary>入力が置き換わっていないことを確かめてから行う確定した判定一件の追記</summary>
    /// <remarks>
    /// 実行していない扱いの判定は先に伝えた判定の取り下げ
    /// 取り下げは入力の内容に依らないので置き換わった後でも伝えるもの
    /// 先に伝えた判定に代わる判定が入力の置き換わり後に届いたときは代わりの判定は採れず先の判定も使えないと分かっているので先の判定を取り下げ
    /// </remarks>
    /// <param name="id">判定を確定した変異の連番</param>
    /// <param name="verdict">確定した判定</param>
    public void Record(MutantId id, MutantVerdict verdict)
    {
        if (verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.NotRun })
        {
            admitted.TryRemove(id, out _);
            record(id, verdict);
        }
        else if (!IsReplaced())
        {
            admitted[id] = verdict;
            record(id, verdict);
        }
        else if (admitted.TryRemove(id, out _))
        {
            record(id, new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
        }
    }

    /// <summary>段が投げた file の例外が入力の置き換わりによるものかの判定</summary>
    /// <param name="exception">段が投げた例外</param>
    /// <returns>file を読み書きできなかった例外であり入力が置き換わっていれば真</returns>
    public bool Explains(Exception exception) =>
        exception is IOException or UnauthorizedAccessException && IsReplaced();

    /// <summary>入力が置き換わる前に確定した判定だけを段の結果に残す仕上げ</summary>
    /// <param name="state">段の判定を足した対象結果(段が例外で終わったなら段の前の対象結果)</param>
    /// <param name="ids">段で判定する変異</param>
    /// <returns>
    /// 置き換わっていなければ受けた結果のまま
    /// 置き換わっていれば確定していなかった変異を入力の置き換わりを理由とする未判定にした結果
    /// </returns>
    public TargetResult Settle(TargetResult state, IEnumerable<MutantId> ids)
    {
        if (!IsReplaced())
        {
            return state;
        }

        var verdicts = new Dictionary<MutantId, MutantVerdict>(state.Verdicts);
        var detections = new Dictionary<MutantId, DetectionRow>(state.Detections);
        foreach (var id in ids)
        {
            var verdict = Settled(id, verdicts.GetValueOrDefault(id));
            verdicts[id] = verdict;
            if (verdict is MutantVerdict.Unjudged)
            {
                detections.Remove(id);
            }
        }

        return state with
        {
            Verdicts = verdicts,
            Detections = detections,
        };
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await stopping.ConfigureAwait(false);
        stop.Dispose();
    }

    /// <summary>入力が置き換わった段での変異一件の判定</summary>
    /// <remarks>
    /// 置き換わる前に確定した判定は段の結果でなく記録した判定を採る方針
    /// その後の入力で段の結果が変わっている可能性
    /// 指定で外した変異は実行の結果に依らないもの
    /// 利用者の取り消しで止まった変異はその理由を残す方針
    /// </remarks>
    private MutantVerdict Settled(MutantId id, MutantVerdict? verdict)
    {
        if (admitted.TryGetValue(id, out var before))
        {
            return before;
        }

        var stands =
            verdict is MutantVerdict.Ignored
            || (
                requested.IsCancellationRequested
                && verdict
                    is MutantVerdict.Unjudged
                    {
                        Cause: UnjudgedCause.NotRun or UnjudgedCause.Interrupted
                    }
            );
        return stands
            ? verdict!
            : new MutantVerdict.Unjudged(new UnjudgedCause.InputsChanged(replaced));
    }

    /// <summary>入力の照合と初めて置き換わりを見つけたときの段の停止</summary>
    /// <remarks>判定の確定を伝える lane の中で受け手の後始末を走らせないように待たずに行う停止の通知</remarks>
    private bool IsReplaced()
    {
        if (replaced.Count > 0)
        {
            return true;
        }

        var found = inputs.Changed(scope);
        if (found.Count == 0)
        {
            return false;
        }

        lock (gate)
        {
            if (replaced.Count == 0)
            {
                replaced = found;
                stopping = stop.CancelAsync();
            }
        }

        return true;
    }
}
