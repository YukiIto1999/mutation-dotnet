using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>Linux の基準経路での子孫の停止と終了観測の検査</summary>
public sealed class ChildProcessesFacts
{
    /// <summary>proc stat の状態から数えた起動時刻の列の位置</summary>
    private const int StartTimeOffset = 19;

    /// <summary>標準出力を手放し、親を離れて process の木の外へ出た長寿命の子を残せる native host</summary>
    /// <remarks>子は process の木を辿る停止では届かず、専用 group の停止でだけ止まる</remarks>
    private const string NativeHost = """
        command -v sleep >/dev/null || exit 125
        child=$( (sleep 600 </dev/null >/dev/null 2>&1 & printf '%s' "$!") )
        IFS= read -r stat <"/proc/$child/stat" || exit 125
        printf '%s\n' 'host stdout'
        printf '%s\n' 'host stderr' >&2
        printf '%s\n' "$stat" > "$1"
        case "$2" in
            normal) exit 0 ;;
            crash) kill -KILL "$$" ;;
            *) exec sleep 600 ;;
        esac
        """;

    /// <summary>root の正常終了・異常終了・期限・取り消しで子が実行を続けないこと</summary>
    /// <param name="mode">native host の終わり方</param>
    /// <param name="expectedExitCode">root の終了コード。外部停止では不在</param>
    [Test]
    [Arguments("normal", 0)]
    [Arguments("crash", 137)]
    [Arguments("timeout", null)]
    [Arguments("cancel", null)]
    public async Task Native_child_does_not_outlive_its_host(string mode, int? expectedExitCode)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("mutation-native-child-");
        var clock = new ManualClock();
        using var cancellation = new CancellationTokenSource();
        try
        {
            var marker = Path.Combine(directory.FullName, "child.stat");
            var timeout = TimeSpan.FromMinutes(5);
            var run = ChildProcesses.RunAsync(
                ["/bin/sh", "-c", NativeHost, "native-host", marker, mode],
                directory.FullName,
                timeout,
                null,
                cancellation.Token,
                clock: clock
            );
            if (mode is "cancel" or "timeout" && await ChildStartsAsync(run, marker))
            {
                await (mode == "cancel" ? cancellation.CancelAsync() : clock.ExpireAsync(timeout));
            }

            var exit = await run;
            await Assert.That(exit.StartFailure).IsNull();
            await Assert.That(exit.ExitCode).IsEqualTo(expectedExitCode);
            await Assert.That(exit.TimedOut).IsEqualTo(mode == "timeout");
            await Assert.That(exit.Cancelled).IsEqualTo(mode == "cancel");
            await Assert.That(exit.OutputTail).Contains("host stdout");
            await Assert.That(exit.OutputTail).Contains("host stderr");
            await Assert.That(await StillRunningAsync(await File.ReadAllTextAsync(marker))).IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>取り消しで殺した dotnet の子が、.NET の runtime の診断の socket と debugger の pipe を一時 directory に残さないこと</summary>
    /// <remarks>期限で殺す場合も同じ停止の経路を通る。MSBuild の Exec が台本を置く MSBuildTemp は .NET の runtime の file ではない</remarks>
    [Test]
    public async Task A_dotnet_child_stopped_while_running_leaves_no_runtime_files_in_the_temporary_directory()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("mutation-dotnet-child-");
        using var cancellation = new CancellationTokenSource();
        try
        {
            var temporary = Directory.CreateDirectory(Path.Combine(directory.FullName, "tmp")).FullName;
            var marker = Path.Combine(directory.FullName, "started");
            var project = Path.Combine(directory.FullName, "hang.proj");
            await File.WriteAllTextAsync(project, $"""
                <Project>
                  <Target Name="Hang">
                    <WriteLinesToFile File="{marker}" Lines="started" Overwrite="true" />
                    <Exec Command="sleep 60" />
                  </Target>
                </Project>
                """);
            var run = ChildProcesses.RunDotnetAsync(
                ["msbuild", project, "-nologo"],
                directory.FullName,
                TimeSpan.FromSeconds(60),
                cancellation.Token,
                new("TMPDIR", temporary)
            );
            if (await ChildStartsAsync(run, marker))
            {
                await cancellation.CancelAsync();
            }

            var exit = await run;
            await Assert.That(exit.Cancelled).IsTrue();
            await Assert.That(Directory.EnumerateFileSystemEntries(temporary).Select(Path.GetFileName)
                .Where(name => name!.StartsWith("dotnet-diagnostic-", StringComparison.Ordinal)
                    || name.StartsWith("clr-debug-pipe-", StringComparison.Ordinal))).IsEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>監視の標準エラーを group の外の子孫が持ち続けても、出力の吸い上げを猶予の間だけ待ち、監視が書いた root の終了コードを受け取ること</summary>
    [Test]
    public async Task Root_exit_code_is_read_while_an_escaped_descendant_holds_the_supervisor_output()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("mutation-escaped-holder-");
        var marker = Path.Combine(directory.FullName, "holder.pid");
        // root は、子孫が新しい session へ移って監視の標準エラーを開き終えたことを fifo で受けてから終わる
        const string host = """
            mkfifo "$1.ready" || exit 125
            setsid /bin/sh -c 'printf ready >"$0"; exec sleep 60' "$1.ready" 9>"/proc/$PPID/fd/2" </dev/null >/dev/null 2>&1 &
            printf '%s\n' "$!" > "$1"
            read -r ready <"$1.ready" || :
            exit 3
            """;
        try
        {
            var clock = new ManualClock();
            var run = ChildProcesses.RunAsync(["/bin/sh", "-c", host, "escaping-host", marker], directory.FullName, TimeSpan.FromMinutes(5), null,
                CancellationToken.None, clock: clock);
            await Task.WhenAny(run, clock.ExpireAsync(ChildProcesses.DrainGrace));

            var exit = await run;
            await Assert.That(exit.StartFailure).IsNull();
            await Assert.That(exit.ExitCode).IsEqualTo(3);
            await Assert.That(clock.Started(ChildProcesses.DrainGrace)).IsTrue();
        }
        finally
        {
            if (File.Exists(marker) && int.TryParse(await File.ReadAllTextAsync(marker), out var holder))
            {
                try
                {
                    using var escaped = System.Diagnostics.Process.GetProcessById(holder);
                    escaped.Kill(entireProcessTree: true);
                }
                catch (ArgumentException)
                {
                    // 既に終わっている
                }
            }

            directory.Delete(recursive: true);
        }
    }

    /// <summary>子が自分の識別を記録し終えるまでの待ち</summary>
    /// <param name="run">記録前に起動できず終わる場合の検知に使う走行</param>
    /// <param name="marker">実際に起動した子の記録</param>
    /// <returns>記録を見つけたら真。走行が先に終わったら偽</returns>
    private static async Task<bool> ChildStartsAsync(Task<ChildExit> run, string marker)
    {
        while (!run.IsCompleted)
        {
            if (File.Exists(marker) && (await File.ReadAllTextAsync(marker)).EndsWith('\n'))
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        return false;
    }

    /// <summary>PID が再利用されても元の子だけを判定する生存確認</summary>
    /// <param name="originalStat">子の発生時に記録した proc stat</param>
    /// <returns>同じ起動時刻を持つ子が zombie ではない状態で残る場合に true</returns>
    private static async Task<bool> StillRunningAsync(string originalStat)
    {
        var pid = originalStat[..originalStat.IndexOf(' ', StringComparison.Ordinal)];
        var currentStat = $"/proc/{pid}/stat";
        var startTime = StatFields(originalStat)[StartTimeOffset];
        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!grace.IsCancellationRequested)
        {
            try
            {
                var fields = StatFields(await File.ReadAllTextAsync(currentStat));
                if (fields[StartTimeOffset] != startTime || fields[0] is "Z" or "X")
                {
                    return false;
                }
            }
            catch (IOException) when (!File.Exists(currentStat))
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        return true;
    }

    /// <summary>任意の括弧を含み得る executable 名を除いた proc stat の状態以降の列</summary>
    /// <param name="stat">proc stat の一行</param>
    /// <returns>第 3 欄の状態から始まる列</returns>
    private static string[] StatFields(string stat) =>
        stat[(stat.LastIndexOf(") ", StringComparison.Ordinal) + 2)..].Split(' ');
}
