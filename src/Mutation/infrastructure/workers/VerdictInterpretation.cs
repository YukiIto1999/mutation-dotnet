using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>テストの観測を得られなかった worker とのやり取りから判定を確かめられなかった理由への変換</summary>
/// <remarks>テストの観測を伴う応答からの判定を行うのは RunEvidence だけ</remarks>
public static class VerdictInterpretation
{
    /// <summary>
    /// テストの観測を得られなかった run の結末
    /// worker の終了や端末出力だけでは検出に数えない扱い
    /// </summary>
    /// <param name="exchange">run 指示の応答と worker の出力</param>
    /// <param name="workerExited">worker process が終了していたか</param>
    /// <returns>
    /// 期限か常駐メモリの上限を超えて止めたなら timeout の候補
    /// それ以外は応答の欠けた理由を伴う未判定
    /// </returns>
    public static MutantVerdict Unobserved(WorkerExchange exchange, bool workerExited) =>
        exchange switch
        {
            { EvidenceFailure: { } failure } => RunnerFailed(failure),
            { Overrun: Overrun.Deadline } => new MutantVerdict.TimedOut(),
            { Overrun: Overrun.Memory exceeded } => new MutantVerdict.TimedOut(
                MemoryJudgement.Describe(exceeded.LimitBytes)
            ),
            { Response: { } response } => RunnerFailed(
                $"the worker answered the run with {Describe(response)}"
            ),
            _ when workerExited => RunnerFailed("the worker exited before reporting a test result"),
            _ => RunnerFailed("the worker gave no answer to the run"),
        };

    /// <summary>init 指示のやり取りが worker を開けなかった理由の導出</summary>
    /// <param name="init">init 指示の応答と worker の出力</param>
    /// <returns>変異の判定を確かめられなかった理由</returns>
    public static UnjudgedCause.RunnerFailure InitFailure(WorkerExchange init) =>
        init switch
        {
            { EvidenceFailure: { } failure } => new(failure),
            { Response: WorkerResponse.Failed failed } => new(
                $"the test host did not open: {failed.Error}"
            ),
            { Response: { } response } => new(
                $"the worker answered init with {Describe(response)}"
            ),
            { Overrun: Overrun.Deadline } => new("the test host did not open before its deadline"),
            { Overrun: Overrun.Memory exceeded } => new(
                $"the test host did not open: {MemoryJudgement.Describe(exceeded.LimitBytes)}"
            ),
            _ => new("the worker exited before the test host opened"),
        };

    /// <summary>判定を確かめられなかった変異の確定結果の組み立て</summary>
    private static MutantVerdict.Unjudged RunnerFailed(string detail) =>
        new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure(detail));

    /// <summary>
    /// run か init への想定外の応答の記述
    /// 失敗の応答には worker が示した理由を使用
    /// </summary>
    private static string Describe(WorkerResponse response) =>
        response is WorkerResponse.Failed failed
            ? $"a failure: {failed.Error}"
            : $"an unexpected {response.GetType().Name} response";
}
