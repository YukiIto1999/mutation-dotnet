using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.MatrixWorkerScript;

namespace Mutation.Tests;

/// <summary>検出行列の一往復を途中で打ち切ったときの受理済みのセルと証跡の検査</summary>
public sealed class WorkerClientMatrixFacts
{
    /// <summary>台本の worker に課す常駐メモリの上限</summary>
    private const long MemoryLimit = 100;

    /// <summary>
    /// 取り消しのときだけ受理済みの行を捨てること
    /// どの停止でも途中通知と停止理由を同じ要求の証跡に残すこと
    /// </summary>
    [Test]
    [Arguments("deadline")]
    [Arguments("memory")]
    [Arguments("cancelled")]
    [Arguments("broken-pipe")]
    [Arguments("end-of-stream")]
    public async Task A_stopped_matrix_retains_only_admissible_cells_and_records_the_interruption(
        string stop
    )
    {
        using var run = Script(Cell, Killed, crash: stop == "end-of-stream");
        using var cancellation = new CancellationTokenSource();
        var timing = new InterruptedAfterCell(stop, cancellation);
        var launch = Recording(run) with
        {
            Timing = timing,
            MemoryLimitBytes = MemoryLimit,
            Footprint = _ => timing.Bloated ? MemoryLimit + 1 : 1,
        };
        var marker = Path.Join(launch.ResultsDirectory, "normal-exit");
        var environment = new Dictionary<string, string>
        {
            ["MUTATION_SCRIPTED_EXIT_MARKER"] = marker,
        };
        WorkerExchange exchange;
        using (var client = await WorkerClient.StartAsync(launch, environment))
        {
            exchange = await client.SendAsync(Request, Patience.Limit, cancellation.Token);
        }

        await Assert.That(exchange.Response).IsNull();
        await Assert
            .That(exchange.Overrun)
            .IsEqualTo(
                stop switch
                {
                    "deadline" => new Overrun.Deadline(),
                    "memory" => new Overrun.Memory(MemoryLimit),
                    _ => null,
                }
            );
        if (stop == "cancelled")
        {
            await Assert.That(exchange.Interrupted).IsNull();
        }
        else
        {
            var row = exchange.Interrupted!.Row(
                [new(0), new(1)],
                new TestRoster(Request.TestIds, [1, 1])
            );
            await Assert.That(row.Failed.Single()).IsEqualTo(new TestIndex(0));
            await Assert.That(row.NotRun.Single()).IsEqualTo(new TestIndex(1));
            await Assert.That(row.InterruptedRuns.Single().RunId).IsEqualTo(Request.MatrixRunId);
        }
        if (stop != "end-of-stream")
            await Assert.That(File.Exists(marker)).IsFalse();
        var evidence = await RecordsAsync(launch);
        var progress = evidence[1].GetProperty("progress");
        await Assert.That(progress.GetProperty("runId").GetGuid()).IsEqualTo(Request.MatrixRunId);
        await Assert.That(progress.GetProperty("failedIds")[0].GetString()).IsEqualTo("A");
        await Assert.That(evidence[2].GetProperty("stop").GetString()).IsEqualTo(stop);
        await Assert
            .That(
                evidence.Select(record => record.GetProperty("seq").GetInt32()).Distinct().Single()
            )
            .IsEqualTo(1);
    }

    /// <summary>不正な途中通知の後で期限が尽きても時間切れでなく通知の不備として未判定にすること</summary>
    [Test]
    public async Task An_invalid_cell_takes_precedence_over_a_later_deadline()
    {
        using var run = Script(Cell with { FailedIds = ["foreign"] }, Killed);
        using var cancellation = new CancellationTokenSource();
        var launch = Recording(run) with
        {
            Timing = new InterruptedAfterCell("deadline", cancellation),
        };
        using var client = await WorkerClient.StartAsync(launch);

        var exchange = await client.SendAsync(Request, Patience.Limit);

        await Assert.That(exchange.Overrun).IsNull();
        await Assert.That(exchange.Interrupted).IsNull();
        await Assert.That((exchange.Response as WorkerResponse.Failed)?.Error).Contains("foreign");
        await Assert
            .That((await RecordsAsync(launch))[^1].GetProperty("stop").GetString())
            .IsEqualTo("deadline");
    }

    /// <summary>途中通知の一行だけを読み終えた時点で予算か常駐メモリの上限を使い切るか次の読み取りを中断する時計</summary>
    private sealed class InterruptedAfterCell(string stop, CancellationTokenSource source)
        : WorkerTiming
    {
        private readonly ScriptedTiming.LogicalClock clock = new();
        private volatile bool received;

        /// <summary>途中通知の後に台本の常駐メモリが上限を超えているかを示す値</summary>
        public bool Bloated => received && stop == "memory";

        // 台本が装う切断では worker が生きているため終了の通知なし
        public override TimeSpan ExitNotice =>
            stop == "broken-pipe" ? TimeSpan.Zero : base.ExitNotice;

        public override TimeProvider Clock => clock;

        public override async Task<string?> WaitAsync(
            Task<string?> response,
            int processId,
            int sequence,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            if (received && stop == "broken-pipe")
                throw new IOException("response pipe");
            if (Bloated)
            {
                // 最終応答の無い接続の終わり(見張りが worker を止めた後)
                while (ScriptedWorkerRun.IsRunning(processId))
                    await Task.Delay(25, cancellation);
                return null;
            }
            if (received && stop == "cancelled")
            {
                await source.CancelAsync();
                cancellation.ThrowIfCancellationRequested();
            }
            var line = await response.WaitAsync(cancellation);
            if (stop == "deadline")
                clock.Advance((long)Patience.Limit.TotalMilliseconds);
            received = true;
            return line;
        }
    }
}
