using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>直列の対照の順をたどる常駐 worker での証明付き共有実行</summary>
/// <remarks>
/// テストを対照の順に一件ずつ不活性で流し未決の変異が通る位置では実行の前後の状態を照合
/// 作り直した worker では省ける位置を除いて前の位置をたどり直す手順
/// 省ける位置の決め方の記載先は <see cref="WalkReplay"/>
/// 不活性の実行で対象とテストの状態が変わる位置では事前状態を揃えられないので変異を走らせない扱い
/// その変異と第三者の library の状態だけが変わる位置の変異は残りの位置で失敗する単位を探すためだけに走らせて新規 process でその単位から検査
/// 変異の実行で対象とテストの状態が戻らなければ worker を作り直して前の位置まで不活性でたどり直す手順
/// 不活性の実行では変わらない library の状態を変異が変えたときは証明できる変異を次に走らせる前に作り直し
/// 証明できない変異はどの状態から走らせても失敗する単位を探すだけなので同じ worker で続行
/// cache の多い library ではたどる時間のほとんどが作り直しにかかる時間
/// 照合する状態には見えない所があるので対照に使うのは不活性の実行の成功
/// 変異を走らせた worker で後の位置の不活性のテストが失敗すればその worker での成功に基づく扱いを取り下げて新規 process での検査に回す手順
/// 検出のあった位置では最後に不活性でもう一度走らせて失敗すれば繰り返しに耐えない単位なのでその位置で走らせた変異も同じ検査に回す手順
/// 変異を走らせていない worker で不活性のテストが失敗するか worker を開けなければ順をたどれないので残りを新規 process での検査に回す手順
/// </remarks>
/// <param name="launch">worker の起動情報</param>
/// <param name="basis">直列の対照の観測</param>
/// <param name="ledger">変異ごとの扱いの台帳</param>
/// <param name="deadlines">応答を待つ上限の決め方</param>
/// <param name="settle">
/// 扱いが決まった変異の受け取り先
/// 確定した変異に後から新規 process での検査を伝える可能性
/// </param>
/// <param name="advanced">
/// 位置とその位置で終えた実行の数の受け取り先
/// たどるのを終えたときに位置に渡すのは単位の数
/// </param>
internal sealed partial class CertifiedWalk(
    WorkerLaunchPlan launch,
    WalkBasis basis,
    WalkLedger ledger,
    RunDeadlines deadlines,
    Action<MutantPlan, WalkDecision> settle,
    Action<int, int> advanced
)
{
    /// <summary>今使っている worker</summary>
    private WalkWorker? worker;

    /// <summary>cache のように変異によらず変わる第三者の library の状態の根(不活性の実行でも変わることを確認)</summary>
    private readonly HashSet<string> shifting = new(StringComparer.Ordinal);

    /// <summary>作り直した worker でのたどり直しの記録</summary>
    private readonly WalkReplay replay = new();

    /// <summary>
    /// 不活性の実行では変わらない library の状態を今の worker で変異が変えたかどうかを示す値
    /// そこからの一歩では変異の判定も位置が変えうる状態も証明なし
    /// </summary>
    private bool strayed;

    /// <summary>
    /// 開いた worker の数
    /// 作り直すたびに変異を一つ以上走らせ終えているか省かないたどり直しに切り替えるので開いた数は有限
    /// </summary>
    private int opened;

    /// <summary>worker を作り直した回数(捨てた後に開き直さずに終えた分は除外)</summary>
    internal int Restarts => Math.Max(0, opened - 1);

    /// <summary>
    /// 扱いを変えうる位置がなくなるまで順をたどる処理
    /// 途中で終えた場合は残りの変異の扱いを台帳に未決のまま残す処理
    /// </summary>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>
    /// 順をたどれなくなった理由(たどり終えれば不在)
    /// 取り消しを受けたときの理由の有無は不定
    /// </returns>
    internal async Task<string?> RunAsync(CancellationToken cancellation)
    {
        try
        {
            var obstacle = await FollowAsync(cancellation).ConfigureAwait(false);
            if (!cancellation.IsCancellationRequested)
            {
                advanced(basis.Units.Count, 0);
            }

            return obstacle;
        }
        finally
        {
            worker?.Dispose();
        }
    }

    /// <summary>位置ごとの不活性の実行と変異の実行と対照(たどれなくなれば途中で終了)</summary>
    private async Task<string?> FollowAsync(CancellationToken cancellation)
    {
        var position = 0;
        while (
            position < basis.Units.Count
            && !ledger.Finished
            && !cancellation.IsCancellationRequested
        )
        {
            advanced(position, 0);
            var obstacle =
                await ReadyAsync(position, cancellation).ConfigureAwait(false)
                ?? await AdvanceAsync(position, cancellation).ConfigureAwait(false);
            if (obstacle is not null)
            {
                if (cancellation.IsCancellationRequested || !Recover(obstacle))
                {
                    return obstacle;
                }

                Restart();
                continue;
            }

            if (
                await MutantsAsync(position, cancellation).ConfigureAwait(false)
                && !cancellation.IsCancellationRequested
            )
            {
                await ConfirmAsync(position, cancellation).ConfigureAwait(false);
                position++;
            }
        }

        return null;
    }

    /// <summary>不活性の実行の失敗をこの worker だけのものとみなして作り直せるかどうかの判定(作り直しても同じなら偽)</summary>
    private bool Recover(string obstacle)
    {
        if (worker is { Activated: true })
        {
            Isolate(ledger.RefuteWorker(), $"after its covering tests passed, {obstacle}");
            return true;
        }

        return worker is not null && replay.Distrust();
    }

    /// <summary>worker がなければ開いてこの位置の前まで不活性でたどり直す処理(できなければその理由)</summary>
    private async Task<string?> ReadyAsync(int position, CancellationToken cancellation)
    {
        if (worker is not null)
        {
            return null;
        }

        worker = await WalkWorker
            .OpenAsync(launch, basis, deadlines, cancellation)
            .ConfigureAwait(false);
        if (worker is null)
        {
            return "the walk could not open a worker";
        }

        opened++;
        foreach (var i in replay.Before(position))
        {
            var replayed = await worker
                .InertAsync(i, observe: replay.Abridges, cancellation)
                .ConfigureAwait(false);
            if (replayed.IsFailed(out var obstacle, out var stepped))
            {
                return obstacle.Failure;
            }

            if (replay.Abridges)
            {
                Learn(i, stepped);
            }
        }

        return null;
    }

    /// <summary>証明できない変異を新規 process での検査に引き渡す処理</summary>
    private void Isolate(IReadOnlyList<MutantPlan> plans, string reason)
    {
        foreach (var plan in plans)
        {
            settle(plan, new WalkDecision.Isolate(reason));
        }
    }

    /// <summary>根拠にできなくなった worker を捨てて次の位置の前に作り直させる処理</summary>
    private void Restart()
    {
        worker?.Dispose();
        worker = null;
        strayed = false;
        ledger.ChangeWorker();
    }

    /// <summary>開いている worker(開く前に使えば状態の誤り)</summary>
    private WalkWorker Active =>
        worker ?? throw new InvalidOperationException("the walk has no open worker");
}
