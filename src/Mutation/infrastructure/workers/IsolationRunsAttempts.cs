using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public sealed partial class IsolationRuns
{
    /// <summary>同時本数の絞りとメモリの入場を待ってからの新規 worker での一巡(取り消しで待ちを抜けたら不在)</summary>
    /// <remarks>
    /// この変異の worker を先に起動していればその worker が占めた枠のまま使用
    /// 枠を得てから次の計画の worker を先行起動
    /// </remarks>
    private async Task<Attempt?> AttemptAsync(
        WorkerRequest.Run request,
        RunAllowance allowance,
        MutantPlan? next,
        CancellationToken cancellation
    )
    {
        if (
            !TryTakeStaged(request.MutantId, out var ready)
            && !await EnterAsync(cancellation).ConfigureAwait(false)
        )
        {
            return null;
        }

        try
        {
            if (next is not null)
            {
                Prepare(next, cancellation);
            }

            return await StartAndRunAsync(
                    request,
                    allowance.BudgetMs,
                    ready ?? StartAsync(request.MutantId, allowance.MemoryBytes, cancellation),
                    cancellation
                )
                .ConfigureAwait(false);
        }
        finally
        {
            admission.Exit();
            gate.Release();
        }
    }

    /// <summary>
    /// 同時本数の絞りとメモリの入場の待機
    /// 取り消しで待ちを抜けたら偽(枠の保有なし)
    /// </summary>
    private async Task<bool> EnterAsync(CancellationToken cancellation)
    {
        try
        {
            await gate.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (await admission.EnterAsync(cancellation).ConfigureAwait(false))
        {
            return true;
        }

        gate.Release();
        return false;
    }

    /// <summary>新規 worker の初期化の確かめから run の応答までの一巡</summary>
    private async Task<Attempt> StartAndRunAsync(
        WorkerRequest.Run request,
        double budgetMs,
        Task<Started> ready,
        CancellationToken cancellation
    )
    {
        using var started = await ready.ConfigureAwait(false);
        var (client, init, total) = started;
        if (init.Response is not WorkerResponse.Opened)
        {
            return new Attempt(
                init,
                false,
                launch.Timing.Clock.GetElapsedTime(total).TotalMilliseconds,
                0,
                VerdictInterpretation.InitFailure(init)
            );
        }
        if (
            launch.Strict
            && detectionMatrix
            && request is { RequireFullRoster: true, AllFailures: true, MutantId: >= 0 }
            && init.Response is WorkerResponse.Opened { SupportsUnfilteredRoster: true }
        )
        {
            request = request with { MatrixRunId = Guid.NewGuid() };
        }

        var clock = launch.Timing.Clock;
        var run = clock.GetTimestamp();
        var exchange = await client
            .SendAsync(request, deadlines.For(budgetMs), cancellation)
            .ConfigureAwait(false);
        var runMs = clock.GetElapsedTime(run).TotalMilliseconds;
        var peak = client.MeasurePeak();
        return new Attempt(
            exchange,
            client.HasExited,
            launch.Timing.Clock.GetElapsedTime(total).TotalMilliseconds,
            runMs,
            null,
            peak
        );
    }
}
