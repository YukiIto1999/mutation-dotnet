using System.Collections.Concurrent;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>判定の一つの段の間の入力の見張りと、入力が置き換わってから確定した判定の差し止め</summary>
/// <remarks>
/// 判定が確定するたびに入力を照合する。照合より前に確定した判定は、捕捉したときの内容だけから得たので残す。
/// 置き換わりを見つけたら段を止め、それより後の判定は、どの内容に対する結果か決められないので採らず、記録もしない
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

    /// <summary>利用者の取り消しか、入力の置き換わりで段を止める要求</summary>
    private readonly CancellationTokenSource stop;

    /// <summary>入力が置き換わる前に確定した判定</summary>
    private readonly ConcurrentDictionary<MutantId, MutantVerdict> admitted = new();

    /// <summary>複数の lane が同時に見つけた置き換わりを、一度だけ段の停止に移す排他</summary>
    private readonly object gate = new();

    /// <summary>置き換わった入力。見つけていなければ空</summary>
    private volatile IReadOnlyList<string> replaced = [];

    /// <summary>段を止める要求の、受け手への通知</summary>
    private Task stopping = Task.CompletedTask;

    /// <summary>段の開始。入力が既に置き換わっていれば、始めから止まっている</summary>
    /// <param name="inputs">入力の見張り</param>
    /// <param name="scope">この段の判定が前提にする入力の範囲</param>
    /// <param name="record">確定した判定の追記先。複数の lane から呼ぶ</param>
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

    /// <summary>確定した判定一件の、入力が置き換わっていないことを確かめてからの追記</summary>
    /// <remarks>
    /// 実行していない扱いの判定は、先に伝えた判定の取り下げである。取り下げは入力の内容に依らないので、置き換わった後でも伝える。
    /// 置き換わった後に、先に伝えた判定に代わる判定が届いたときは、代わりの判定は採れず、先の判定も使えないと分かっているので取り下げる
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

    /// <summary>段が投げた file の例外が、入力の置き換わりによるものか</summary>
    /// <param name="exception">段が投げた例外</param>
    /// <returns>file を読み書きできなかった例外で、入力が置き換わっていれば真</returns>
    public bool Explains(Exception exception) =>
        exception is IOException or UnauthorizedAccessException && IsReplaced();

    /// <summary>段の結果の、入力が置き換わる前に確定した判定だけを残す仕上げ</summary>
    /// <param name="state">段の判定を足した対象結果。段が例外で終わったなら、段の前の対象結果</param>
    /// <param name="ids">段で判定する変異</param>
    /// <returns>置き換わっていなければ受けた結果のまま。置き換わっていれば、確定していなかった変異をその理由の未判定にした結果</returns>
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

    /// <summary>入力が置き換わった段での、変異一件の判定</summary>
    /// <remarks>置き換わる前に確定した判定は、段の結果でなく記録した判定を採る。段の結果は、その後の入力で変わっていることがある。指定で外した変異は実行の結果に依らない。利用者の取り消しで止まった変異は、その理由を残す</remarks>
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

    /// <summary>入力の照合と、初めて置き換わりを見つけたときの段の停止</summary>
    /// <remarks>判定の確定を伝える lane の中で受け手の後始末を走らせないよう、停止は待たずに伝える</remarks>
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
