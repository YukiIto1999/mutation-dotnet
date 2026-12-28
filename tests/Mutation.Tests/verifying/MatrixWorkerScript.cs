using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>検出行列の一往復を証跡に記録する台本の worker と、その要求、途中通知、最終応答</summary>
internal static class MatrixWorkerScript
{
    /// <summary>二件のテストの全ての失敗を集める検出行列の要求</summary>
    internal static readonly WorkerRequest.Run Request = new(1, ["A", "B"], AllFailures: true)
    {
        RequireFullRoster = true,
        MatrixRunId = Guid.NewGuid(),
    };

    /// <summary>A の失敗を伝える途中通知の一行</summary>
    internal static readonly WorkerResponse.MatrixBatch Cell = new(Guid.Empty, [], ["A"], true);

    /// <summary>A で検出した最終応答</summary>
    internal static readonly WorkerResponse.RunCompleted Killed = new(
        WorkerContract.OutcomeKilled,
        "A",
        2,
        1,
        true
    );

    /// <summary>途中通知の一行の後に最終応答を返すか、最終応答の前に終わる台本の worker</summary>
    internal static ScriptedWorkerRun Script(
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

    /// <summary>証跡を結果の directory に書かせる起動条件</summary>
    internal static WorkerLaunchPlan Recording(ScriptedWorkerRun run) =>
        run.Launch with
        {
            Host = run.Launch.Host with { EvidenceDirectory = run.Launch.ResultsDirectory },
        };

    /// <summary>結果の directory にただ一つある証跡の全ての行</summary>
    internal static async Task<JsonElement[]> RecordsAsync(WorkerLaunchPlan launch)
    {
        var path = Directory.GetFiles(launch.ResultsDirectory, "*.jsonl").Single();
        return
        [
            .. (await File.ReadAllLinesAsync(path)).Select(line =>
                JsonSerializer.Deserialize<JsonElement>(line)
            ),
        ];
    }
}
