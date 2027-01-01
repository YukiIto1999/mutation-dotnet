using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

internal sealed partial class CertifiedWalk
{
    /// <summary>この位置のテストを不活性で流して状態の変化に応じて未決の変異の扱いを決める処理(成功しなければその理由)</summary>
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

    /// <summary>変異に触れられていない状態からの不活性の一歩で分かることの記録(省ける位置と変異によらず変わる library の根)</summary>
    private void Learn(int position, WorkerResponse.Stepped stepped)
    {
        replay.Learn(position, stepped);
        shifting.UnionWith(stepped.LibraryChanges);
    }

    /// <summary>この位置の単位が通る未決の変異を一つずつ走らせる処理(worker を作り直すなら偽)</summary>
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

    /// <summary>
    /// この位置で得た扱いの確定
    /// 検出があれば単位を不活性でもう一度走らせて失敗すれば全て取り下げる手順
    /// </summary>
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
}
