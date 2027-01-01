using System.Diagnostics;
using System.Globalization;
using Mutation.Infrastructure.Workers;
using static Mutation.Tests.MatrixWorkerScript;

namespace Mutation.Tests;

/// <summary>worker を停止するとテストのコードが起動した process が残らないことの検査</summary>
public sealed class WorkerClientDescendantFacts
{
    /// <summary>応答を終えて動いている worker に子 process があれば破棄が子 process まで止めること</summary>
    /// <returns>子 process の終了の観測まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_disposed_after_answering_leaves_no_process_its_tests_started()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var run = Script(Cell, Killed);
        var daemonId = Path.Join(run.Launch.ResultsDirectory, "daemon");
        var client = await WorkerClient.StartAsync(
            run.Launch,
            new Dictionary<string, string> { ["MUTATION_SCRIPTED_DAEMON"] = daemonId }
        );
        await client.SendAsync(Request, Patience.Limit);
        using var daemon = Process.GetProcessById(
            int.Parse(await File.ReadAllTextAsync(daemonId), CultureInfo.InvariantCulture)
        );
        var started = !daemon.HasExited;

        client.Dispose();

        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await daemon.WaitForExitAsync(patience.Token);
        }
        catch (OperationCanceledException)
        {
            daemon.Kill();
            throw;
        }

        await Assert.That(started).IsTrue();
    }
}
