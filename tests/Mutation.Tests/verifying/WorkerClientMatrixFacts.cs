using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>検出行列の一往復を途中で打ち切ったときの、受理済みのセルと証跡の検査</summary>
public sealed class WorkerClientMatrixFacts
{
    /// <summary>台本の worker に課す常駐メモリの上限</summary>
    private const long MemoryLimit = 100;

    private static readonly WorkerRequest.Run Request = new(1, ["A", "B"], AllFailures: true)
    {
        MatrixRunId = Guid.NewGuid(),
    };
    private static readonly WorkerResponse.MatrixBatch Cell = new(Guid.Empty, [], ["A"], true);
    private static readonly WorkerResponse.RunCompleted Killed = new(
        WorkerContract.OutcomeKilled,
        "A",
        2,
        1,
        true
    );

    /// <summary>取り消しだけは受理済みの行を捨て、どの停止でも途中通知と停止理由を同じ要求の証跡に残すこと</summary>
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

    /// <summary>不正な途中通知の後で期限が尽きても、時間切れでなく通知の不備として未判定にすること</summary>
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

    /// <summary>最終応答が失敗ならその診断を保存し、実行と違う種類の応答なら不正な停止として記録すること</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Only_a_protocol_failure_is_kept_as_the_workers_final_answer(
        bool reportedFailure
    )
    {
        using var run = Script(
            Cell,
            reportedFailure ? new WorkerResponse.Failed("host lost") : new WorkerResponse.Done()
        );
        var launch = Recording(run);
        using var client = await WorkerClient.StartAsync(launch);

        var exchange = await client.SendAsync(Request, Patience.Limit);

        await Assert.That(exchange.Interrupted).IsNull();
        await Assert.That(exchange.Response).IsTypeOf<WorkerResponse.Failed>();
        var last = (await RecordsAsync(launch))[^1];
        if (reportedFailure)
        {
            await Assert
                .That(last.GetProperty("response").GetProperty("error").GetString())
                .IsEqualTo("host lost");
        }
        else
        {
            await Assert
                .That(last.GetProperty("stop").GetString())
                .IsEqualTo("invalid-matrix-response");
        }
    }

    /// <summary>途中通知を書けない、または最終応答の証跡を閉じられないときは結果を採らず、最初の保存失敗を伝えて worker を止めること</summary>
    [Test]
    [Arguments(true, "write", "disk full")]
    [Arguments(false, "close", "not saved")]
    public async Task An_unsaved_matrix_is_unjudged_and_its_worker_is_stopped(
        bool failProgress,
        string operation,
        string cause
    )
    {
        using var run = Script(Cell, Killed);
        var launch = Recording(run);
        var marker = Path.Join(launch.ResultsDirectory, "normal-exit");
        var environment = new Dictionary<string, string>
        {
            ["MUTATION_SCRIPTED_EXIT_MARKER"] = marker,
        };
        WorkerExchange exchange;
        using (var client = await WorkerClient.StartAsync(launch, environment))
        {
            exchange = await client.ExchangeAndCloseAsync(
                Request,
                Patience.Limit,
                new BrokenEvidence(failProgress),
                CancellationToken.None
            );
        }

        var verdict = RunEvidence.Judge(
            exchange,
            true,
            new RunExpectation(Request.TestIds, true, false)
        );
        var detail = verdict
            is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure failure }
            ? failure.Detail
            : "";
        await Assert.That(detail).Contains(operation);
        await Assert.That(detail).Contains(cause);
        await Assert.That(detail).Contains(launch.ResultsDirectory);
        await Assert.That(exchange.Interrupted).IsNull();
        await Assert.That(File.Exists(marker)).IsFalse();
    }

    private sealed class BrokenEvidence(bool failProgress) : StreamWriter(Stream.Null)
    {
        public override Task WriteLineAsync(string? value) =>
            failProgress && value!.Contains("\"progress\"", StringComparison.Ordinal)
                ? Task.FromException(new IOException("disk full"))
                : base.WriteLineAsync(value);

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            throw new IOException("not saved");
        }
    }

    /// <summary>応答側の終端を見た worker にさらに要求を書けないときは送信の切断を区別すること</summary>
    [Test]
    public async Task A_write_to_a_worker_that_already_exited_is_a_broken_pipe()
    {
        using var run = Script(Cell, Killed, crash: true);
        var launch = Recording(run);
        using var client = await WorkerClient.StartAsync(launch);
        await client.SendAsync(Request, Patience.Limit);

        var exchange = await client.SendAsync(new WorkerRequest.Shutdown(), Patience.Limit);

        await Assert.That(exchange.Response).IsNull();
        await Assert.That(exchange.Overrun).IsNull();
        var records = await RecordsAsync(launch);
        await Assert.That(records[2].GetProperty("stop").GetString()).IsEqualTo("end-of-stream");
        await Assert.That(records[^1].GetProperty("stop").GetString()).IsEqualTo("broken-pipe");
    }

    /// <summary>テストのコードが起動した process が worker より長く残っても、worker の異常終了が期限を待たずに接続の終わりとして届くこと</summary>
    [Test]
    public async Task A_crash_ends_the_exchange_while_a_process_the_worker_started_lives_on()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var run = Script(Cell, Killed, crash: true);
        var launch = Recording(run) with { Timing = WorkerTiming.System };
        var daemonId = Path.Join(launch.ResultsDirectory, "daemon");
        using var client = await WorkerClient.StartAsync(
            launch,
            new Dictionary<string, string> { ["MUTATION_SCRIPTED_DAEMON"] = daemonId }
        );

        var exchange = await client.SendAsync(Request, Patience.Limit);

        using var daemon = Process.GetProcessById(
            int.Parse(await File.ReadAllTextAsync(daemonId), CultureInfo.InvariantCulture)
        );
        var outlived = !daemon.HasExited;
        daemon.Kill();
        await Assert.That(outlived).IsTrue();
        await Assert.That(exchange.Overrun).IsNull();
        await Assert
            .That((await RecordsAsync(launch))[^1].GetProperty("stop").GetString())
            .IsEqualTo("end-of-stream");
    }

    private static ScriptedWorkerRun Script(
        WorkerResponse.MatrixBatch batch,
        WorkerResponse final,
        bool crash = false
    ) =>
        ScriptedWorkerRun.WithMatrixBatches(
            new Dictionary<string, WorkerResponse.MatrixBatch[]>
            {
                [ScriptedWorkerRun.IsolatedKey(1)] = [batch],
            },
            crash
                ? new Dictionary<string, string[]> { [ScriptedWorkerRun.IsolatedKey(1)] = [] }
                : new Dictionary<string, string[]>(),
            ScriptedWorkerRun.IsolatedAnswer(1, final)
        );

    private static WorkerLaunchPlan Recording(ScriptedWorkerRun run) =>
        run.Launch with
        {
            Host = run.Launch.Host with { EvidenceDirectory = run.Launch.ResultsDirectory },
        };

    private static async Task<JsonElement[]> RecordsAsync(WorkerLaunchPlan launch)
    {
        var path = Directory.GetFiles(launch.ResultsDirectory, "*.jsonl").Single();
        return
        [
            .. (await File.ReadAllLinesAsync(path)).Select(line =>
                JsonSerializer.Deserialize<JsonElement>(line)
            ),
        ];
    }

    /// <summary>途中通知の一行だけを読み終えた時点で予算か常駐メモリの上限を使い切るか、次の読み取りを中断する時計</summary>
    private sealed class InterruptedAfterCell(string stop, CancellationTokenSource source)
        : WorkerTiming
    {
        private readonly ScriptedTiming.LogicalClock clock = new();
        private volatile bool received;

        /// <summary>途中通知の後に、台本の常駐メモリが上限を超えているか</summary>
        public bool Bloated => received && stop == "memory";

        // 台本が装う切断では worker は生きているので、終了の通知は届かない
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
                // 見張りが worker を止めた後の、最終応答の無い接続の終わり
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
