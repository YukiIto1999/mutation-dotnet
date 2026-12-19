using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>台本 worker に渡す台本のキーと応答の組み立て</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>共有の worker が変異の run に答える台本のキー</summary>
    /// <param name="mutantId">変異の連番</param>
    /// <returns>台本のキー</returns>
    public static string SharedKey(int mutantId) => $"{WorkerCall.SharedMode}:{mutantId}";

    /// <summary>隔離 process が変異の run に答える台本のキー。連番に負を渡すと、変異のない対照の run を指す</summary>
    /// <param name="mutantId">変異の連番</param>
    /// <returns>台本のキー</returns>
    public static string IsolatedKey(int mutantId) => $"{WorkerCall.IsolatedMode}:{mutantId}";

    /// <summary>共有の worker が変異の run に返す応答の台本の一件</summary>
    /// <param name="mutantId">変異の連番</param>
    /// <param name="answer">返す応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) SharedAnswer(int mutantId, WorkerResponse answer) =>
        ($"{WorkerCall.SharedMode}:{mutantId}", answer);

    /// <summary>隔離 process が変異の run に返す応答の台本の一件</summary>
    /// <param name="mutantId">変異の連番</param>
    /// <param name="answer">返す応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) IsolatedAnswer(int mutantId, WorkerResponse answer) =>
        ($"{WorkerCall.IsolatedMode}:{mutantId}", answer);

    /// <summary>discover に返す応答の台本の一件</summary>
    /// <param name="answer">不正な種類も指定できる discover の応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) DiscoverAnswer(WorkerResponse answer) =>
        (WorkerCall.DiscoverRequest, answer);

    /// <summary>baseline がテスト一件に返す観測の台本の一件</summary>
    /// <param name="observation">識別子を台本のキーに使うテストの観測</param>
    /// <param name="ambient">そのテストの実行で境界の外に観測された変異の連番</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) BaselineAnswer(WorkerTestResult observation, params int[] ambient) =>
        ($"{WorkerCall.BaselineRequest}:{observation.Id}", new WorkerResponse.Baselined([observation], ambient));

    /// <summary>baseline の指示に失敗で応えさせるテスト一件の台本の一件</summary>
    /// <param name="testId">baseline に失敗を返させるテストの識別子</param>
    /// <param name="error">失敗の理由</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) BaselineFailure(string testId, string error) =>
        ($"{WorkerCall.BaselineRequest}:{testId}", new WorkerResponse.Failed(error));

    /// <summary>init に返す応答の台本の一件</summary>
    /// <param name="key">SharedInitKey か IsolatedInitKey</param>
    /// <param name="answer">開設の失敗など台本が決める応答</param>
    /// <returns>台本の一件</returns>
    public static (string Key, WorkerResponse Answer) InitAnswer(string key, WorkerResponse answer) => (key, answer);
}
