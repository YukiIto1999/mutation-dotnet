using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.ScriptedWorker;

/// <summary>検出行列の隔離実行で最終応答の前にCLI へ書く途中結果の台本</summary>
/// <remarks>
/// 本物の worker と同じく選別前の名簿と照合できるホストが要求の識別子を読むのは全件を求められた run だけ
/// 変異のない run か最初の失敗で打ち切る run の識別子は拒否
/// matrix.json は run のキーごとの途中結果の列
/// この列を使うのは識別子を読む run だけ
/// 途中結果の RunId が空なら要求の識別子に置き換え
/// 同じキーの crashes.json が要求に当たれば途中結果を書いた後で最終応答を書かずに process を終了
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

    /// <summary>
    /// 選別前の名簿と照合できるホストかどうかを示す値
    /// 照合の可否は開設の応答で決定
    /// 開設せずに run だけを受けた process は照合できるホスト扱い
    /// </summary>
    private bool supportsUnfilteredRoster = true;

    /// <summary>途中結果の台本の読み込み</summary>
    /// <param name="resultsDirectory">台本を置く directory</param>
    /// <returns>run のキー別の途中結果(file が無ければ空)</returns>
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

    /// <summary>この run で読む実行の識別子(読まない run では不在)</summary>
    private Guid? RunId(WorkerRequest.Run run) =>
        supportsUnfilteredRoster && run.RequireFullRoster ? run.MatrixRunId : null;

    /// <summary>途中結果を送れない run に識別子が付いていたときの本物の worker と同じ失敗(無ければ不在)</summary>
    private WorkerResponse.Failed? MatrixRefusal(WorkerRequest.Run run) =>
        RunId(run) is not null && (!run.AllFailures || run.MutantId < 0)
            ? new WorkerResponse.Failed("matrix receipts require the requested preactivated mutant")
            : null;

    /// <summary>実行の識別子を持つ run の途中結果の用意</summary>
    /// <param name="key">run の台本のキー</param>
    /// <param name="run">受けた run の指示</param>
    /// <param name="crashing">台本がこの run で process を終えるか</param>
    /// <returns>
    /// 途中結果を用意したなら真
    /// process の終了は途中結果を書いた後まで延期
    /// </returns>
    private bool StageProgress(string key, WorkerRequest.Run run, bool crashing)
    {
        if (RunId(run) is not { } id || !matrix.TryGetValue(key, out var batches))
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

    /// <summary>直前の run の途中結果の取り出し(取り出した途中結果は消える形)</summary>
    /// <returns>最終応答の前に書く途中結果</returns>
    public WorkerResponse[] TakeProgress()
    {
        var progress = pendingProgress;
        pendingProgress = [];
        return progress;
    }

    /// <summary>途中結果の後で終える台本なら最終応答を書かずに process を終える処理</summary>
    /// <param name="leaving">終える直前に行うこと</param>
    /// <returns>終えない台本での継続までの非同期処理</returns>
    public async Task CrashAfterProgressAsync(Func<Task> leaving)
    {
        if (crashAfterProgress)
        {
            await leaving();
            Environment.Exit(CrashExitCode);
        }
    }

    /// <summary>実行の識別子を持つ run の最終応答への識別子の添付(台本が識別子を決めていれば変更なし)</summary>
    /// <param name="answer">台本の最終応答</param>
    /// <param name="run">受けた run の指示</param>
    /// <returns>本物の worker と同じく要求の識別子を持つ最終応答</returns>
    private WorkerResponse WithRunId(WorkerResponse answer, WorkerRequest.Run run) =>
        answer is WorkerResponse.RunCompleted { MatrixRunId: null } completed
        && RunId(run) is { } id
            ? completed with
            {
                MatrixRunId = id,
            }
            : answer;
}
