using System.Diagnostics;
using System.Globalization;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.MatrixWorkerScript;

namespace Mutation.Tests;

/// <summary>検出行列の一往復で worker との接続が切れたときの、切れ方の区別の検査</summary>
public sealed class WorkerClientMatrixDisconnectionFacts
{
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

    /// <summary>接続の終わりが worker の終了より先に届いても、終了を待ち、終わった worker として伝えること</summary>
    [Test]
    public async Task A_connection_that_ends_before_the_worker_is_reported_after_the_exit()
    {
        using var run = Script(Cell, Killed, crash: true);
        using var client = await WorkerClient.StartAsync(
            run.Launch with
            {
                Timing = new PatientNotice(),
            },
            new Dictionary<string, string> { ["MUTATION_SCRIPTED_LINGER_MS"] = "500" }
        );

        var exchange = await client.SendAsync(Request, Patience.Limit);

        await Assert.That(client.HasExited).IsTrue();
        await Assert.That(exchange.Response).IsNull();
        await Assert.That(exchange.Overrun).IsNull();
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

    /// <summary>混んだ機でも、接続を閉じた worker の終了を十分に待つ時計</summary>
    private sealed class PatientNotice : WorkerTiming
    {
        /// <inheritdoc />
        public override TimeSpan ExitNotice => Patience.Limit;
    }
}
