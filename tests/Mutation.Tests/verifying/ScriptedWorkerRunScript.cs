using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>台本 worker に渡す台本のキーと応答の組み立て</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>応答せずに process を終える run の台本の file 名(Mutation.ScriptedWorker と共有)</summary>
    private const string CrashFileName = "crashes.json";

    /// <summary>テストが test host ごと落とすように run の応答を返さず process を終える台本</summary>
    /// <param name="crashes">
    /// run のキーからテスト識別子の列への対応
    /// 列の全ての識別子が要求したテストに含まれれば process を終了(空の列なら常に終了)
    /// </param>
    /// <param name="script">指示のキーに対する応答の台本</param>
    /// <returns>異常終了の台本を書いた検査環境</returns>
    public static ScriptedWorkerRun WithCrashes(
        IReadOnlyDictionary<string, string[]> crashes,
        params (string Key, WorkerResponse Answer)[] script
    )
    {
        var run = new ScriptedWorkerRun(script);
        run.AddCrashes(crashes);
        return run;
    }

    /// <summary>この台本への指定の追加(run の応答を返さず process を終了)</summary>
    /// <param name="crashes">
    /// run のキーからテスト識別子の列への対応
    /// 列の全ての識別子が要求したテストに含まれれば process を終了(空の列なら常に終了)
    /// </param>
    public void AddCrashes(IReadOnlyDictionary<string, string[]> crashes) =>
        File.WriteAllText(
            Path.Combine(directory, CrashFileName),
            JsonSerializer.Serialize(crashes, Serializer)
        );

    /// <summary>共有の worker が変異の run に答える台本のキー</summary>
    /// <param name="mutantId">変異の連番</param>
    /// <returns>台本のキー</returns>
    public static string SharedKey(int mutantId) => $"{WorkerCall.SharedMode}:{mutantId}";

    /// <summary>
    /// 隔離 process が変異の run に答える台本のキー
    /// 連番に負を渡したときに指すのは変異のない対照の run
    /// </summary>
    /// <param name="mutantId">変異の連番</param>
    /// <returns>台本のキー</returns>
    public static string IsolatedKey(int mutantId) => $"{WorkerCall.IsolatedMode}:{mutantId}";

    /// <summary>同じキーの run のうち n 回目だけを指す台本の時計の所要時間のキー(応えない指定には使用不可)</summary>
    /// <param name="key">SharedKey か IsolatedKey で作ったキー</param>
    /// <param name="occurrence">1 から数えた回数</param>
    /// <returns>台本の時計のキー</returns>
    public static string Nth(string key, int occurrence) => $"{key}#{occurrence}";

    /// <summary>
    /// 被覆の帰属を求めない一括の baseline に答える台本のキー
    /// 待ちと所要時間の台本を引くのも同じキー
    /// </summary>
    public const string BatchBaselineKey = "batch-baseline";

    /// <summary>共有の worker が変異の run に返す応答の台本の一件</summary>
    /// <param name="mutantId">変異の連番</param>
    /// <param name="answer">返す応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) SharedAnswer(
        int mutantId,
        WorkerResponse answer
    ) => ($"{WorkerCall.SharedMode}:{mutantId}", answer);

    /// <summary>隔離 process が変異の run に返す応答の台本の一件</summary>
    /// <param name="mutantId">変異の連番</param>
    /// <param name="answer">返す応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) IsolatedAnswer(
        int mutantId,
        WorkerResponse answer
    ) => ($"{WorkerCall.IsolatedMode}:{mutantId}", answer);

    /// <summary>この列のテストだけを求めた run に隔離 process が返す応答の台本の一件(列を問わない応答より優先)</summary>
    /// <param name="mutantId">変異の連番(負なら変異のない対照)</param>
    /// <param name="testIds">求められるテストの識別子をコンマで繋いだ列</param>
    /// <param name="answer">返す応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) SubsetAnswer(
        int mutantId,
        string testIds,
        WorkerResponse answer
    ) => ($"{IsolatedKey(mutantId)}:{testIds}", answer);

    /// <summary>discover に返す応答の台本の一件</summary>
    /// <param name="answer">不正な種類も指定できる discover の応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) DiscoverAnswer(WorkerResponse answer) =>
        (WorkerCall.DiscoverRequest, answer);

    /// <summary>baseline がテスト一件に返す観測の台本の一件</summary>
    /// <param name="observation">識別子を台本のキーに使うテストの観測</param>
    /// <param name="ambient">そのテストの実行で境界の外に観測された変異の連番</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) BaselineAnswer(
        WorkerTestResult observation,
        params int[] ambient
    ) =>
        (
            $"{WorkerCall.BaselineRequest}:{observation.Id}",
            new WorkerResponse.Baselined([observation], ambient)
        );

    /// <summary>baseline の指示に失敗で応えさせるテスト一件の台本の一件</summary>
    /// <param name="testId">baseline に失敗を返させるテストの識別子</param>
    /// <param name="error">失敗の理由</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) BaselineFailure(
        string testId,
        string error
    ) => ($"{WorkerCall.BaselineRequest}:{testId}", new WorkerResponse.Failed(error));

    /// <summary>init に返す応答の台本の一件</summary>
    /// <param name="key">SharedInitKey か IsolatedInitKey</param>
    /// <param name="answer">開設の失敗など台本が決める応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) InitAnswer(
        string key,
        WorkerResponse answer
    ) => (key, answer);
}
