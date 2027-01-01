using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>子 process を起動する前の取り消しと監視が自ら停止しなかった終わり方の扱いの検査</summary>
public sealed class ChildProcessesSupervisorFacts
{
    /// <summary>
    /// 監視の引数から終了コードの file の path を探す root の中の command
    /// 監視の引数はこの command の文も含むので選ぶのは絶対 path の行だけ
    /// </summary>
    private const string FindExitFile =
        """tr '\0' '\n' <"/proc/$PPID/cmdline" | grep '^/.*/mutation-child-exit-'""";

    /// <summary>走行の前に取り消されていれば起動できない作業 directory でも起動を試みず取り消しとして終わること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_run_cancelled_before_start_does_not_start_the_child()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var missing = Path.Combine(Path.GetTempPath(), $"mutation-absent-{Guid.NewGuid():N}");

        var exit = await ChildProcesses.RunAsync(
            ["/bin/sh", "-c", "exit 0"],
            missing,
            new RunLimits(Patience.Limit),
            null,
            cancellation.Token
        );

        await Assert.That(exit.Cancelled).IsTrue();
        await Assert.That(exit.StartFailure).IsNull();
        await Assert.That(exit.ExitCode).IsNull();
    }

    /// <summary>作業 directory が無くて起動できない子は取り消しや終了と区別して起動できない理由を返すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_child_that_cannot_start_returns_the_reason()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"mutation-absent-{Guid.NewGuid():N}");

        var exit = await ChildProcesses.RunAsync(
            ["/bin/sh", "-c", "exit 0"],
            missing,
            new RunLimits(Patience.Limit),
            null,
            CancellationToken.None
        );

        await Assert.That(exit.StartFailure).IsNotNull();
        await Assert.That(exit.StartFailure!).Contains(missing);
        await Assert
            .That(exit.StartFailure!.Contains("setsid: ", StringComparison.Ordinal))
            .IsEqualTo(OperatingSystem.IsLinux());
        await Assert.That(exit.Cancelled).IsFalse();
        await Assert.That(exit.ExitCode).IsNull();
        await Assert.That(exit.OutputTail).IsEmpty();
    }

    /// <summary>監視が専用 group の停止でなく外からの signal で終われば終了コードの file に値があっても group の停止を確かめられない失敗にすること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_supervisor_ended_by_another_signal_does_not_report_the_exit_file()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("mutation-signalled-supervisor-");
        // root が監視を SIGTERM で止めるのは終了コードの file へ 0 を書けたときだけ
        const string host = $"""
            exit_file=$({FindExitFile})
            printf '0\n' >"$exit_file" && kill -TERM "$PPID"
            """;
        try
        {
            var clock = new ManualClock();
            var run = ChildProcesses.RunAsync(
                ["/bin/sh", "-c", host],
                directory.FullName,
                new RunLimits(Patience.Limit),
                null,
                CancellationToken.None,
                clock: clock
            );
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

    /// <summary>制御 pipe を閉じた後に監視が専用 group ごと止まったときだけ停止を確かめたことにすること</summary>
    /// <param name="ending">制御 pipe が閉じた後の監視の終わり方</param>
    /// <param name="confirmed">停止を確かめたか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("kill -KILL $$", true)]
    [Arguments("exit 125", false)]
    public async Task A_stop_is_confirmed_only_when_the_supervisor_was_killed_with_its_group(
        string ending,
        bool confirmed
    )
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var start = new ProcessStartInfo("/bin/sh")
        {
            ArgumentList = { "-c", $"read _; {ending}" },
            UseShellExecute = false,
            RedirectStandardInput = true,
        };
        using var supervisor = Process.Start(start)!;

        await Assert
            .That(
                await LinuxChildProcess.StopAsync(
                    supervisor,
                    supervisor.StandardInput,
                    Patience.Limit
                )
            )
            .IsEqualTo(confirmed);
    }

    /// <summary>監視が終了コードを書く file は利用者だけが開ける directory にあり終了コードを読んだ後に残らないこと</summary>
    /// <remarks>file の path は監視の引数として他の利用者にも見える情報</remarks>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_exit_file_lies_in_an_owner_only_directory_that_is_deleted_after_the_run()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var exit = await ChildProcesses.RunAsync(
            ["/bin/sh", "-c", $"""dirname "$({FindExitFile})" | xargs stat -c '%a %n' """],
            Path.GetTempPath(),
            new RunLimits(Patience.Limit),
            null,
            CancellationToken.None
        );

        await Assert.That(exit.ExitCode).IsEqualTo(0);
        var (mode, directory) = exit.OutputTail.TrimEnd().Split(' ', 2) switch
        {
            [var first, var second] => (first, second),
            var other => throw new InvalidOperationException(string.Join(' ', other)),
        };
        await Assert.That(mode).IsEqualTo("700");
        await Assert.That(Path.GetFileName(directory)).StartsWith("mutation-child-exit-");
        await Assert.That(Directory.Exists(directory)).IsFalse();
    }
}
