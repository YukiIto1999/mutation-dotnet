
using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>worker とのやり取りの結末から確定結果への変換</summary>
public static class VerdictInterpretation
{
    /// <summary>run のやり取り全体からの確定結果の導出</summary>
    /// <remarks>
    /// worker の終了や端末出力だけでは確定できない失敗テストの帰属
    /// </remarks>
    /// <param name="exchange">run 指示の応答と worker の出力</param>
    /// <param name="workerExited">worker process が終了していたか</param>
    /// <returns>応答に基づく判定または応答の欠落理由を伴う未判定</returns>
    public static MutantVerdict Settle(WorkerExchange exchange, bool workerExited) =>
        exchange switch
        {
            { EvidenceFailure: { } failure } => RunnerFailed(failure),
            { DeadlineExpired: true } => new MutantVerdict.TimedOut(),
            { Response: WorkerResponse.RunCompleted completed } => Interpret(
                completed.Outcome, completed.FailedTestIds is { Count: > 0 } ids ? ids[0] : completed.KillerTest),
            { Response: { } response } => RunnerFailed($"the worker answered the run with {Describe(response)}"),
            { Response: null } when workerExited => RunnerFailed("the worker exited before reporting a test result"),
            _ => RunnerFailed("the worker gave no answer to the run"),
        };

    /// <summary>run の結末の値と検出テスト名からの確定結果の導出。worker が約束した三つの値以外は、生存と見なさず runner の失敗にする</summary>
    /// <param name="outcome">worker が返した結末の値</param>
    /// <param name="killerTest">最初に失敗したテストの表示名</param>
    /// <returns>結末に対応する確定結果。未知の値は runner の失敗の未判定</returns>
    public static MutantVerdict Interpret(string outcome, string? killerTest) =>
        outcome switch
        {
            WorkerContract.OutcomeKilled when !string.IsNullOrWhiteSpace(killerTest) => new MutantVerdict.Killed(killerTest),
            WorkerContract.OutcomeKilled => RunnerFailed("the worker reported a failure without identifying a failed test"),
            WorkerContract.OutcomeHitLimit => RunnerFailed("the probe budget was exhausted without a confirmed test or deadline outcome"),
            WorkerContract.OutcomeSurvived => new MutantVerdict.Survived(),
            _ => RunnerFailed($"the worker reported an unknown run outcome '{outcome}'"),
        };

    /// <summary>init 指示のやり取りが worker を開けなかった理由の導出</summary>
    /// <param name="init">init 指示の応答と worker の出力</param>
    /// <returns>変異の判定を確かめられなかった理由</returns>
    public static UnjudgedCause.RunnerFailure InitFailure(WorkerExchange init) =>
        init switch
        {
            { EvidenceFailure: { } failure } => new(failure),
            { Response: WorkerResponse.Failed failed } => new($"the test host did not open: {failed.Error}"),
            { Response: { } response } => new($"the worker answered init with {Describe(response)}"),
            { DeadlineExpired: true } => new("the test host did not open before its deadline"),
            _ => new("the worker exited before the test host opened"),
        };

    /// <summary>判定を確かめられなかった変異の確定結果の組み立て</summary>
    private static MutantVerdict.Unjudged RunnerFailed(string detail) =>
        new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure(detail));

    /// <summary>run または init への想定外の応答の記述。失敗の応答は worker が示した理由を使う</summary>
    private static string Describe(WorkerResponse response) =>
        response is WorkerResponse.Failed failed ? $"a failure: {failed.Error}" : $"an unexpected {response.GetType().Name} response";
}
