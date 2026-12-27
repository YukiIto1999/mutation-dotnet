using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>直列の対照の順をたどる常駐 worker での証明付き共有実行</summary>
/// <remarks>
/// テストを対照の順に一件ずつ不活性で流し、未決の変異が通る位置では実行の前後の状態を照合する
/// 作り直した worker では、省ける位置を除いて前の位置をたどり直す。省ける位置の決め方は <see cref="WalkReplay"/> にある
/// 不活性の実行で対象とテストの状態が変わる位置では、事前状態を揃えられないので変異を走らせない
/// その変異と、第三者の library の状態だけが変わる位置の変異は、残りの位置で失敗する単位を探すためだけに走らせ、新規 process でその単位から検査する
/// 変異の実行で対象とテストの状態が戻らなければ、worker を作り直して前の位置まで不活性でたどり直す
/// 変異が、不活性の実行では変わらない library の状態を変えたときは、証明できる変異を次に走らせる前に作り直す
/// 証明できない変異は、どの状態から走らせても失敗する単位を探すだけなので、同じ worker で続ける。cache の多い library では作り直しがたどる時間のほとんどを占める
/// 照合する状態には見えない所があるので、不活性の実行の成功を対照に使う
/// 変異を走らせた worker で後の位置の不活性のテストが失敗すれば、その worker での成功に基づく扱いを取り下げて新規 process での検査に回す
/// 検出のあった位置では最後に不活性でもう一度走らせ、失敗すれば繰り返しに耐えない単位なので、その位置で走らせた変異を同じく回す
/// 変異を走らせていない worker で不活性のテストが失敗するか、worker を開けなければ順をたどれないので、残りを新規 process での検査に回す
/// </remarks>
/// <param name="launch">worker の起動情報</param>
/// <param name="basis">直列の対照の観測</param>
/// <param name="ledger">変異ごとの扱いの台帳</param>
/// <param name="deadlines">応答を待つ上限の決め方</param>
/// <param name="settle">扱いが決まった変異の受け取り先。確定した変異に、後から新規 process での検査を伝えることがある</param>
/// <param name="advanced">位置と、その位置で終えた実行の数の受け取り先。たどるのを終えれば、位置に単位の数を渡す</param>
internal sealed class CertifiedWalk(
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

    /// <summary>不活性の実行でも変わることを見た、第三者の library の状態の根。cache のように、変異によらず変わる</summary>
    private readonly HashSet<string> shifting = new(StringComparer.Ordinal);

    /// <summary>作り直した worker でのたどり直しの記録</summary>
    private readonly WalkReplay replay = new();

    /// <summary>不活性の実行では変わらない library の状態を、今の worker で変異が変えたか。そこからの一歩は、変異の判定も、位置の変えうる状態も証明しない</summary>
    private bool strayed;

    /// <summary>開いた worker の数。作り直すたびに変異を一つ以上走らせ終えているか、省かないたどり直しに切り替えるので、限りがある</summary>
    private int opened;

    /// <summary>worker を作り直した回数。捨てた後に開き直さずに終えた分は数えない</summary>
    internal int Restarts => Math.Max(0, opened - 1);

    /// <summary>順を、扱いを変えうる位置がなくなるまでたどる。途中で終えれば、残りの変異の扱いを台帳に未決のまま残す</summary>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>順をたどれなくなった理由。たどり終えれば不在。取り消しを受けたときの有無は決まらない</returns>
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

    /// <summary>位置ごとの不活性の実行と変異の実行と対照。たどれなくなれば途中で終える</summary>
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

    /// <summary>不活性の実行の失敗を、この worker だけのものとみなして作り直せるか。作り直しても同じなら偽</summary>
    private bool Recover(string obstacle)
    {
        if (worker is { Activated: true })
        {
            Isolate(ledger.RefuteWorker(), $"after its covering tests passed, {obstacle}");
            return true;
        }

        return worker is not null && replay.Distrust();
    }

    /// <summary>worker がなければ開き、この位置の前まで不活性でたどり直す。できなければその理由</summary>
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

    /// <summary>この位置のテストを不活性で流し、状態の変化に応じて未決の変異の扱いを決める。成功しなければその理由</summary>
    private async Task<string?> AdvanceAsync(int position, CancellationToken cancellation)
    {
        var pending = ledger.Pending(position);
        var inert = await Active
            .InertAsync(position, observe: pending.Count > 0, cancellation)
            .ConfigureAwait(false);
        if (inert.IsFailed(out var obstacle, out var stepped))
        {
            return obstacle.Failure;
        }

        if (pending.Count == 0)
        {
            return null;
        }

        if (!strayed)
        {
            Learn(position, stepped);
        }

        if (stepped.Changes.Count > 0)
        {
            var reason =
                $"the covering test changed the process state: {string.Join(", ", stepped.Changes.Take(3))}";
            Isolate(ledger.Bar(pending, position, reason), reason);
        }
        else if (stepped.LibraryChanges.Count > 0)
        {
            ledger.Doubt(
                pending,
                $"the covering test changed the state of a third-party library reached from {string.Join(", ", stepped.LibraryChanges.Take(3))}"
            );
        }

        return null;
    }

    /// <summary>変異に触れられていない状態からの不活性の一歩で分かる、省ける位置と、変異によらず変わる library の根の記録</summary>
    private void Learn(int position, WorkerResponse.Stepped stepped)
    {
        replay.Learn(position, stepped);
        shifting.UnionWith(stepped.LibraryChanges);
    }

    /// <summary>この位置の単位が通る未決の変異を一つずつ走らせる。worker を作り直すなら偽</summary>
    private async Task<bool> MutantsAsync(int position, CancellationToken cancellation)
    {
        var pending = ledger.Pending(position);
        for (var i = 0; i < pending.Count; i++)
        {
            var plan = pending[i];
            if (strayed && ledger.Certifiable(plan.MutantId))
            {
                Restart();
                return false;
            }

            advanced(position, i + 1);
            var activated = await Active
                .ActivatedAsync(position, plan.MutantId, cancellation)
                .ConfigureAwait(false);
            if (cancellation.IsCancellationRequested)
            {
                break;
            }

            if (activated.IsFailed(out var lost, out var stepped))
            {
                ledger.Isolate(plan.MutantId);
                Isolate([plan], lost.Failure);
                Restart();
                return false;
            }

            if (
                ledger.Observe(plan, position, basis.Ids(position), stepped)
                is WalkDecision.Isolate unproven
            )
            {
                settle(plan, unproven);
            }

            if (stepped.Changes.Count > 0)
            {
                Restart();
                return false;
            }

            strayed |= !shifting.IsSupersetOf(stepped.LibraryChanges);
        }

        return true;
    }

    /// <summary>この位置で得た扱いの確定。検出があれば単位を不活性でもう一度走らせ、失敗すれば全て取り下げる</summary>
    private async Task ConfirmAsync(int position, CancellationToken cancellation)
    {
        if (
            ledger.NeedsControl
            && (
                await Active
                    .InertAsync(position, observe: false, cancellation)
                    .ConfigureAwait(false)
            ).IsFailed(out var refutation, out _)
        )
        {
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            Isolate(
                ledger.RefutePosition(),
                $"when its covering tests were repeated, {refutation.Failure}"
            );
            Restart();
            return;
        }

        foreach (var (plan, decision) in ledger.Confirm())
        {
            settle(plan, decision);
        }
    }

    /// <summary>証明できない変異の、新規 process での検査への引き渡し</summary>
    private void Isolate(IReadOnlyList<MutantPlan> plans, string reason)
    {
        foreach (var plan in plans)
        {
            settle(plan, new WalkDecision.Isolate(reason));
        }
    }

    /// <summary>根拠にできなくなった worker を捨て、次の位置の前に作り直させる</summary>
    private void Restart()
    {
        worker?.Dispose();
        worker = null;
        strayed = false;
        ledger.ChangeWorker();
    }

    /// <summary>開いている worker。開く前に使えば状態の誤り</summary>
    private WalkWorker Active =>
        worker ?? throw new InvalidOperationException("the walk has no open worker");
}
