using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.MatrixWorkerScript;

namespace Mutation.Tests;

/// <summary>検出行列の最終応答のうち証跡に残すものと、証跡を保存できないときの判定の検査</summary>
public sealed class WorkerClientMatrixFinalAnswerFacts
{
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

    /// <summary>途中通知の書き込みか、最終応答の後の閉じで失敗する証跡の書き手</summary>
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
}
