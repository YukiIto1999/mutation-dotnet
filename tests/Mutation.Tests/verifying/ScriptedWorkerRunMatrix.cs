using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>strict の検出行列で新規 process が最終応答の前に途中結果を返す台本</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>Mutation.ScriptedWorker と共有する途中結果の台本の file 名</summary>
    private const string MatrixFileName = "matrix.json";

    /// <summary>全件の隔離実行で途中結果を返す strict の起動情報の台本</summary>
    /// <remarks>
    /// 新規 process の init では選別前の名簿と照合できるホストとしての応答
    /// 途中結果の RunId が空なら worker が要求の識別子に置き換え
    /// </remarks>
    /// <param name="batches">run のキーから途中結果の列への対応</param>
    /// <param name="crashes">run のキーから途中結果の後で process を終えるテスト識別子の列への対応</param>
    /// <param name="script">指示のキーに対する最終応答の台本</param>
    /// <returns>途中結果の台本を書いた検査環境</returns>
    public static ScriptedWorkerRun WithMatrixBatches(
        IReadOnlyDictionary<string, WorkerResponse.MatrixBatch[]> batches,
        IReadOnlyDictionary<string, string[]> crashes,
        params (string Key, WorkerResponse Answer)[] script
    )
    {
        var run = WithCrashes(
            crashes,
            [
                (IsolatedInitKey, new WorkerResponse.Opened { SupportsUnfilteredRoster = true }),
                .. script,
            ]
        );
        File.WriteAllText(
            Path.Combine(run.directory, MatrixFileName),
            JsonSerializer.Serialize(batches, Serializer)
        );
        run.launch = run.launch with { Strict = true };
        return run;
    }

    /// <summary>検出行列を求める隔離 process での一件の実行</summary>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="plan">隔離の実行形の変異計画</param>
    /// <param name="strict">strict の走行かどうかを示す値(偽なら review)</param>
    /// <returns>確定結果と検出行列の行</returns>
    public async Task<IsolationOutcome> IsolateMatrixAsync(
        TestRoster roster,
        MutantPlan plan,
        bool strict = true
    )
    {
        using var isolations = new IsolationRuns(
            launch with
            {
                Strict = strict,
            },
            roster,
            detectionMatrix: true,
            Deadlines,
            lanes: 1,
            Admission()
        );
        return await isolations.RunAsync(plan, CancellationToken.None);
    }
}
