using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>子 process を起動する前の取り消しと、監視が自ら停止しなかった終わり方の扱いの検査</summary>
public sealed class ChildProcessesSupervisorFacts
{
    /// <summary>走行の前に取り消されていれば、起動できない作業 directory でも起動を試みず、取り消しとして終わること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_run_cancelled_before_start_does_not_start_the_child()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var missing = Path.Combine(Path.GetTempPath(), $"mutation-absent-{Guid.NewGuid():N}");

        var exit = await ChildProcesses.RunAsync(["/bin/sh", "-c", "exit 0"], missing, new RunLimits(Patience.Limit), null, cancellation.Token);

        await Assert.That(exit.Cancelled).IsTrue();
        await Assert.That(exit.StartFailure).IsNull();
        await Assert.That(exit.ExitCode).IsNull();
    }

    /// <summary>監視が専用 group の停止でなく外からの signal で終われば、終了コードの file に値があっても group の停止を確かめられない失敗にすること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_supervisor_ended_by_another_signal_does_not_report_the_exit_file()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("mutation-signalled-supervisor-");
        // root は監視の引数から終了コードの file を探して 0 を書き、監視を SIGTERM で止める
        const string host = """
            exit_file=$(tr '\0' '\n' <"/proc/$PPID/cmdline" | grep 'mutation-child-exit-')
            printf '0\n' >"$exit_file"
            kill -TERM "$PPID"
            """;
        try
        {
            var clock = new ManualClock();
            var run = ChildProcesses.RunAsync(["/bin/sh", "-c", host], directory.FullName, new RunLimits(Patience.Limit), null, CancellationToken.None,
                clock: clock);
            await Task.WhenAny(run, clock.ExpireAsync(ChildProcesses.DrainGrace));

            var exit = await run;
            await Assert.That(exit.ExitCode).IsNull();
            await Assert.That(exit.StartFailure).IsNotNull();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
