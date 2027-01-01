using System.Collections.Immutable;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>
/// 前回の保存から継承した判定
/// その一部を実行し直して確かめる照合
/// </summary>
/// <remarks>
/// strict だけが行う照合
/// 走行ごとに無作為に選び直す標本(継承した判定があれば一件以上)
/// 標本の判定が一件でも食い違えば継承した判定を一件も信用しない方針
/// </remarks>
/// <param name="mode">検査の方式</param>
/// <param name="inherited">前回の保存から継承した判定</param>
internal sealed class InheritanceAudit(
    VerificationMode mode,
    IReadOnlyDictionary<MutantId, MutantVerdict> inherited
)
{
    /// <summary>継承した判定のうち実行し直して照合する割合</summary>
    private const double Fraction = 0.1;

    /// <summary>継承した判定と実行し直した判定を比べる粒度</summary>
    private enum VerdictClass
    {
        /// <summary>テストが検出した場合の判定</summary>
        Detected,

        /// <summary>テストが検出しなかった場合の判定</summary>
        Undetected,

        /// <summary>compiler が拒否した場合の判定</summary>
        Rejected,

        /// <summary>実行したが判定を確定できなかった状態</summary>
        Unsettled,
    }

    /// <summary>実行し直す変異</summary>
    private readonly HashSet<MutantId> sample =
        mode == VerificationMode.Strict ? SampleOf(inherited) : [];

    /// <summary>前回の保存から継承した判定(標本も含めたもの)</summary>
    public IReadOnlyDictionary<MutantId, MutantVerdict> Inherited => inherited;

    /// <summary>実行せずに継承した判定を採る変異の数</summary>
    public int KeptCount => inherited.Count - sample.Count;

    /// <summary>実行せずに継承した判定を採る変異か</summary>
    /// <param name="id">変異の連番</param>
    public bool Keeps(MutantId id) => inherited.ContainsKey(id) && !sample.Contains(id);

    /// <summary>標本を照合しながら継承した判定を持つ記録に追記する処理の開始</summary>
    /// <remarks>
    /// 標本の食い違いを見つけた時点で記録を実行で確かめた判定だけに置き換える処理
    /// 照合の終わりまで置き換えを待つ場合はその前に走行が止まると否定された判定が記録に残り次の走行が継承
    /// 確かめ直せなかった標本に継承した判定を書き戻す処理
    /// 先に追記した判定が取り下げられたときも記録は継承した判定に復帰
    /// </remarks>
    /// <param name="journal">継承した判定を書いて始めた記録</param>
    /// <param name="withoutInherited">実行で確かめた判定から保存内容への写像(保存内容は継承した判定を持たないもの)</param>
    /// <returns>確定した判定の追記先(複数の lane から呼び出し可能)</returns>
    public Action<MutantId, MutantVerdict> Recording(
        IVerdictJournal journal,
        Func<IReadOnlyDictionary<MutantId, MutantVerdict>, SnapshotSaveRequest> withoutInherited
    )
    {
        var gate = new object();
        var observed = new Dictionary<MutantId, MutantVerdict>();
        var refuted = false;
        return (id, verdict) =>
        {
            lock (gate)
            {
                observed[id] = verdict;
                if (refuted || !inherited.TryGetValue(id, out var previous))
                {
                    journal.Append(id, verdict);
                    return;
                }

                refuted = Agrees(previous, verdict) == false;
                if (refuted)
                {
                    journal.Restart(withoutInherited(observed.ToImmutableDictionary()));
                    return;
                }

                journal.Append(id, ClassOf(verdict) is null ? previous : verdict);
            }
        };
    }

    /// <summary>実行し直した標本と継承した判定の照合(継承した判定を採ってよければ真)</summary>
    /// <remarks>
    /// 判定を確かめられなかった標本は比べる対象から除外
    /// 一件も比べられなければ継承を裏付けられないので継承した判定は不採用
    /// 途中で止まった走行は未判定を残すので食い違いが無ければ継承した判定を次の走行へ渡す方針
    /// </remarks>
    /// <param name="judged">標本を含む実行の判定</param>
    /// <param name="stopped">判定が途中で止まったか</param>
    /// <param name="progress">照合の結果を伝える通知先</param>
    public bool Accepts(
        IReadOnlyDictionary<MutantId, MutantVerdict> judged,
        bool stopped,
        Action<RunProgress> progress
    )
    {
        if (sample.Count == 0)
        {
            return true;
        }

        bool[] agreements =
        [
            .. sample.Select(id => Agrees(inherited[id], judged[id])).OfType<bool>(),
        ];
        var mismatched = agreements.Count(agreed => !agreed);
        if (agreements.Length > 0 || !stopped)
        {
            progress(new RunProgress.InheritanceAudited(agreements.Length, mismatched));
        }

        return mismatched == 0 && (agreements.Length > 0 || stopped);
    }

    /// <summary>照合のために実行し直す変異の無作為な標本</summary>
    private static HashSet<MutantId> SampleOf(
        IReadOnlyDictionary<MutantId, MutantVerdict> inherited
    )
    {
        MutantId[] ids = [.. inherited.Keys];
        Random.Shared.Shuffle(ids);
        return [.. ids.Take((int)Math.Ceiling(ids.Length * Fraction))];
    }

    /// <summary>継承した判定と実行し直した判定の一致の有無(実行し直した判定が比べられなければ不在)</summary>
    private static bool? Agrees(MutantVerdict previous, MutantVerdict observed) =>
        ClassOf(observed) is { } settled ? settled == ClassOf(previous) : null;

    /// <summary>
    /// 照合に使う判定の粒度
    /// 実行に至らないか機の負荷で測れなかった判定は比べられないので不在
    /// </summary>
    private static VerdictClass? ClassOf(MutantVerdict verdict) =>
        verdict switch
        {
            MutantVerdict.Killed or MutantVerdict.TimedOut => VerdictClass.Detected,
            MutantVerdict.Survived or MutantVerdict.NoCoverage => VerdictClass.Undetected,
            MutantVerdict.CompileError => VerdictClass.Rejected,
            MutantVerdict.Unjudged
            {
                Cause: UnjudgedCause.NotRun
                    or UnjudgedCause.Interrupted
                    or UnjudgedCause.ContendedTimeout
                    or UnjudgedCause.InputsChanged
            } => null,
            _ => VerdictClass.Unsettled,
        };
}
