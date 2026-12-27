using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.ScriptedWorker;

/// <summary>検出行列の隔離実行で、最終応答の前にCLI へ書く途中結果の台本</summary>
/// <remarks>
/// matrix.json は run のキーごとの途中結果の列で、要求が実行の識別子を持つ run だけが読む。RunId が空の途中結果は要求の識別子へ置き換える
/// 同じキーの crashes.json が要求に当たれば、途中結果を書いた後で最終応答を書かずに process を終える
/// </remarks>
internal sealed partial class ScriptedBehavior
{
    /// <summary>途中結果の台本の file 名</summary>
    private const string MatrixFileName = "matrix.json";

    /// <summary>run のキーから途中結果の列への対応</summary>
    private Dictionary<string, WorkerResponse.MatrixBatch[]> matrix = [];

    /// <summary>直前の run の最終応答の前に書く途中結果</summary>
    private WorkerResponse[] pendingProgress = [];

    /// <summary>直前の run の途中結果を書いた後で process を終えるか</summary>
    private bool crashAfterProgress;

    /// <summary>途中結果の台本の読み込み</summary>
    /// <param name="resultsDirectory">台本を置く directory</param>
    /// <returns>run のキー別の途中結果。file が無ければ空</returns>
    private static Dictionary<string, WorkerResponse.MatrixBatch[]> Matrix(string resultsDirectory)
    {
        var path = Path.Combine(resultsDirectory, MatrixFileName);
        return File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, WorkerResponse.MatrixBatch[]>>(
                File.ReadAllText(path),
                Serializer
            ) ?? []
            : [];
    }

    /// <summary>実行の識別子を持つ run の途中結果の用意</summary>
    /// <param name="key">run の台本のキー</param>
    /// <param name="run">受けた run の指示</param>
    /// <param name="crashing">台本がこの run で process を終えるか</param>
    /// <returns>途中結果を用意したなら真。process の終了は途中結果を書いた後へ延びる</returns>
    private bool StageProgress(string key, WorkerRequest.Run run, bool crashing)
    {
        if (run.MatrixRunId is not { } id || !matrix.TryGetValue(key, out var batches))
        {
            return false;
        }

        pendingProgress =
        [
            .. batches.Select(batch =>
                batch.RunId == Guid.Empty ? batch with { RunId = id } : batch
            ),
        ];
        crashAfterProgress = crashing;
        return true;
    }

    /// <summary>直前の run の途中結果の取り出し。取り出した途中結果は消える形</summary>
    /// <returns>最終応答の前に書く途中結果</returns>
    public WorkerResponse[] TakeProgress()
    {
        var progress = pendingProgress;
        pendingProgress = [];
        return progress;
    }

    /// <summary>途中結果の後で終える台本なら、最終応答を書かずに process を終える</summary>
    public void CrashAfterProgress()
    {
        if (crashAfterProgress)
        {
            Environment.Exit(CrashExitCode);
        }
    }

    /// <summary>実行の識別子を持つ run の最終応答への識別子の添付。台本が識別子を決めていれば変えない</summary>
    /// <param name="answer">台本の最終応答</param>
    /// <param name="run">受けた run の指示</param>
    /// <returns>本物の worker と同じく要求の識別子を持つ最終応答</returns>
    private static WorkerResponse WithRunId(WorkerResponse answer, WorkerRequest.Run run) =>
        answer is WorkerResponse.RunCompleted { MatrixRunId: null } completed
        && run.MatrixRunId is { } id
            ? completed with
            {
                MatrixRunId = id,
            }
            : answer;
}
